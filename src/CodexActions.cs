using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

internal sealed class CodexActions
{
    private CodexDesktop desktop;
    private readonly Func<Task<CodexDesktop>> prepare;
    private readonly bool historyFirst;
    private readonly HashSet<CodexDesktop.Chat> selected=new HashSet<CodexDesktop.Chat>();
    private List<CodexDesktop.Chat> source;
    private string firstImported;
    private bool busy,showingSelection,closed;
    internal bool Busy {get{return busy;}}
    internal readonly StackPanel View;
    internal bool MakeTeamDefault {get{return desktop!=null && desktop.LastOpenedIsolated.HasValue && B<CheckBox>("MakeTeamDefault").IsChecked==true;}}
    internal event Action<bool?> Finished;
    internal event Action<Exception> PreparationFailed;

    internal CodexActions(CodexDesktop desktop,bool historyFirst,bool offerDefault=false,
        Func<Task<CodexDesktop>> prepare=null,string origin=null,string binding=null)
    {
        this.desktop=desktop;
        this.prepare=prepare;
        this.historyFirst=historyFirst;
        using(var stream=GetType().Assembly.GetManifestResourceStream("CodexActions.xaml"))
            View=(StackPanel)XamlReader.Load(stream);
        B<CheckBox>("MakeTeamDefault").Visibility=offerDefault?Visibility.Visible:Visibility.Collapsed;
        if(prepare!=null) {
            B<TextBlock>("ChoiceHeading").Text="连接团队 Codex";
            B<TextBlock>("ChoiceSummary").Text="使用团队额度。你的个人 Codex 与原有聊天会保留。";
            B<TextBlock>("TeamOrigin").Text=origin;
            B<Border>("OriginCard").Visibility=Visibility.Visible;
            B<Expander>("BindingDetails").Visibility=Visibility.Visible;
            B<TextBlock>("Binding").Text=binding;
            B<Border>("SeparateChoice").Visibility=Visibility.Collapsed;
            B<TextBlock>("NewDescription").Text="打开独立窗口，从空白聊天开始。";
            B<TextBlock>("NewTitle").Text="独立使用 Switchbox";
            B<Button>("NewChat").Content="开新窗口";
            B<Button>("CancelChoice").Visibility=Visibility.Visible;
        }
        B<Button>("CancelChoice").Click+=delegate { Finish(null); };
        B<Button>("NewChat").Click+=async delegate {
            if(await PrepareDesktop())Open(null,false,"ChoiceStatus",isolated:prepare!=null);
        };
        B<Button>("Separate").Click+=delegate { Open(null,false,"ChoiceStatus",isolated:true); };
        B<Button>("ChooseOld").Click+=async delegate { await ShowHistory(); };
        B<TextBox>("Search").TextChanged+=delegate { Filter(); };
        B<ComboBox>("ProjectFilter").SelectionChanged+=delegate { Filter(); };
        B<ListBox>("Chats").SelectionChanged+=delegate(object sender,SelectionChangedEventArgs args) {
            if(showingSelection)return;
            foreach(CodexDesktop.Chat chat in args.RemovedItems)selected.Remove(chat);
            foreach(CodexDesktop.Chat chat in args.AddedItems)selected.Add(chat);
            SyncConsent(reset:true);
        };
        B<Button>("SelectAll").Click+=delegate {
            if(source==null)return;
            selected.UnionWith(B<ListBox>("Chats").Items.Cast<CodexDesktop.Chat>());
            RestoreVisibleSelection();
            SyncConsent(reset:true);
        };
        B<Button>("ClearSelection").Click+=delegate {
            selected.Clear();
            RestoreVisibleSelection();
            SyncConsent(reset:true);
        };
        B<CheckBox>("Consent").Checked+=delegate { SyncConsent(); };
        B<CheckBox>("Consent").Unchecked+=delegate { SyncConsent(); };
        B<Button>("Cancel").Click+=delegate { Finish(firstImported!=null ? (bool?)true : null); };
        B<Button>("OpenImported").Click+=delegate { if(firstImported!=null)Open(firstImported,true,"CopyStatus"); };
        B<Button>("Copy").Click+=async delegate { await CopySelected(); };
        if(historyFirst) View.Loaded+=async delegate { if(source==null)await ShowHistory(); };
    }

    internal void Close() { closed=true; }

    internal void Back()
    {
        if(busy)return;
        if(!historyFirst && B<StackPanel>("History").Visibility==Visibility.Visible && firstImported==null) {
            B<StackPanel>("Choices").Visibility=Visibility.Visible;
            B<StackPanel>("History").Visibility=Visibility.Collapsed;
            B<CheckBox>("Consent").IsChecked=false;
            B<Button>("ChooseOld").Focus();
        } else Finish(firstImported!=null ? (bool?)true : null);
    }

    private T B<T>(string name) where T : FrameworkElement { return (T)View.FindName(name); }

    private void Finish(bool? action)
    {
        if(!busy && Finished!=null)Finished(action);
    }

    private void Open(string id,bool action,string error,bool isolated=false)
    {
        try { desktop.Open(id,isolated); Finish(action); }
        catch(SystemException) {
            Notice(error,"副本仍保存在本机。请检查 Codex 桌面应用后重试。");
            if(id==null)Notice(error,"无法打开 Codex。请检查桌面应用是否已安装。");
        }
    }

    private async Task<bool> PrepareDesktop()
    {
        if(busy||closed)return false;
        if(desktop!=null)return true;
        SetBusy(true);
        Notice("ChoiceStatus","正在连接团队服务…");
        try { desktop=await prepare(); }
        catch(Exception error) {
            SetBusy(false);
            if(PreparationFailed!=null)PreparationFailed(error);
            return false;
        }
        SetBusy(false);
        Notice("ChoiceStatus",desktop==null?"请先选择 Codex 桌面应用。":null);
        return !closed && desktop!=null;
    }

    private async Task ShowHistory()
    {
        if(busy || !await PrepareDesktop())return;
        B<StackPanel>("Choices").Visibility=Visibility.Collapsed;
        B<StackPanel>("History").Visibility=Visibility.Visible;
        if(source==null) {
            Notice("ListStatus","正在读取本机聊天…");
            SetBusy(true);
            try { SetHistory(await Task.Run(()=>desktop.Chats())); }
            catch(SystemException) { Notice("ListStatus","无法读取本机聊天。返回后可重试。"); }
            finally { SetBusy(false); }
        }
        if(source!=null)Filter();
        B<TextBox>("Search").Focus();
    }

    private void SetHistory(List<CodexDesktop.Chat> chats)
    {
        source=chats;
        var project=B<ComboBox>("ProjectFilter");
        project.ItemsSource=new[]{"全部项目"}.Concat(chats.Select(chat=>chat.ProjectDirectory)
            .Where(path=>!String.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path=>path,StringComparer.OrdinalIgnoreCase));
        project.SelectedIndex=0;
    }

    private void Filter()
    {
        if(source==null)return;
        string text=B<TextBox>("Search").Text.Trim();
        var project=B<ComboBox>("ProjectFilter");
        string folder=project.SelectedIndex>0?(string)project.SelectedItem:null;
        var matches=source.Where(chat=>chat.Matches(text) &&
            (folder==null || String.Equals(chat.ProjectDirectory,folder,StringComparison.OrdinalIgnoreCase))).ToList();
        showingSelection=true;
        var list=B<ListBox>("Chats");
        list.ItemsSource=matches;
        RestoreVisibleSelection();
        Notice("ListStatus",matches.Count==0 ? "没有找到符合条件的本机聊天。" : null);
        SyncConsent();
    }

    private void RestoreVisibleSelection()
    {
        showingSelection=true;
        try {
            var list=B<ListBox>("Chats");
            list.SelectedItems.Clear();
            foreach(CodexDesktop.Chat chat in list.Items)
                if(selected.Contains(chat))list.SelectedItems.Add(chat);
        } finally { showingSelection=false; }
    }

    private void SyncConsent(bool reset=false)
    {
        var consent=B<CheckBox>("Consent");
        if(reset)consent.IsChecked=false;
        consent.IsEnabled=!busy && selected.Count>0;
        var copy=B<Button>("Copy");
        copy.IsEnabled=consent.IsEnabled && consent.IsChecked==true;
        copy.Content=selected.Count>1 ? "导入 "+selected.Count+" 条" : "复制并打开";
        B<TextBlock>("SelectionCount").Text="已选 "+selected.Count+" / "+(source==null ? 0 : source.Count)+" 条";
        B<Button>("SelectAll").IsEnabled=!busy && B<ListBox>("Chats").Items.Cast<CodexDesktop.Chat>().Any(chat=>!selected.Contains(chat));
        B<Button>("ClearSelection").IsEnabled=!busy && selected.Count>0;
    }

    private void SetBusy(bool value)
    {
        busy=value;
        B<TextBox>("Search").IsEnabled=B<ComboBox>("ProjectFilter").IsEnabled=B<ListBox>("Chats").IsEnabled=B<Button>("Cancel").IsEnabled=!value;
        B<Button>("NewChat").IsEnabled=B<Button>("ChooseOld").IsEnabled=B<Button>("Separate").IsEnabled=B<Button>("CancelChoice").IsEnabled=!value;
        B<Button>("OpenImported").IsEnabled=!value;
        SyncConsent();
    }

    private async Task CopySelected()
    {
        if(busy || selected.Count==0 || B<CheckBox>("Consent").IsChecked!=true)return;
        var requested=source.Where(chat=>selected.Contains(chat)).ToList();
        Notice("CopyStatus","正在创建本机副本…");
        SetBusy(true);
        var progress=new Progress<int>(count=>{
            if(busy)Notice("CopyStatus","正在导入 "+count+" / "+requested.Count+" 条…");
        });
        try {
            var result=await Task.Run(()=>desktop.Import(requested,progress));
            if(firstImported==null)firstImported=result.First;
            selected.Clear();
            selected.UnionWith(result.Failed);
            RestoreVisibleSelection();
            SetBusy(false);
            SyncConsent(reset:true);
            if(requested.Count==1 && result.Failed.Count==0) {
                Open(result.First,true,"CopyStatus");
                if(firstImported!=null)B<Button>("OpenImported").Visibility=Visibility.Visible;
                return;
            }
            string summary="已导入 "+result.Created+" 条";
            if(result.Existing>0)summary+="，已有 "+result.Existing+" 条";
            if(result.Failed.Count>0)summary+="，"+result.Failed.Count+" 条未完成，可重试";
            if(firstImported!=null)B<Button>("Cancel").Content="完成";
            Notice("CopyStatus",summary+"。");
            B<Button>("OpenImported").Visibility=firstImported==null?Visibility.Collapsed:Visibility.Visible;
        } catch(SystemException) {
            Notice("CopyStatus","导入未完成。可以重试，已有的副本会自动跳过。");
            SetBusy(false);
            SyncConsent(reset:true);
        }
    }

    private void Notice(string name,string text)
    {
        var label=B<TextBlock>(name);
        label.Text=text;
        label.Visibility=String.IsNullOrEmpty(text)?Visibility.Collapsed:Visibility.Visible;
    }
}
