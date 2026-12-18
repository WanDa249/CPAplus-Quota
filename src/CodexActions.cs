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
    private readonly Func<Sub2QuotaApi.CodexOption,Task<CodexDesktop>> prepare;
    private readonly Func<List<CodexDesktop.Chat>> scanChats;
    private readonly bool historyFirst,useLocalHistory;
    private readonly HashSet<CodexDesktop.Chat> selected=new HashSet<CodexDesktop.Chat>();
    private List<CodexDesktop.Chat> source;
    private string firstImported;
    private bool busy,showingSelection,closed;
    private List<CodexDesktop.Chat> matches;
    internal bool Busy {get{return busy;}}
    internal readonly StackPanel View;
    internal bool MakeTeamDefault {get{return desktop!=null && desktop.LastOpenedIsolated.HasValue && B<CheckBox>("MakeTeamDefault").IsChecked==true;}}
    internal event Action<bool?> Finished;
    internal event Action<Exception> PreparationFailed;
    internal bool IsBusy {get{return busy;}}

    internal CodexActions(CodexDesktop desktop,bool historyFirst,bool offerDefault=false,
        Func<Sub2QuotaApi.CodexOption,Task<CodexDesktop>> prepare=null,string origin=null,string binding=null,
        Sub2QuotaApi.CodexOption[] options=null,Func<List<CodexDesktop.Chat>> scanChats=null,bool useLocalHistory=false)
    {
        this.desktop=desktop;
        this.prepare=prepare;
        this.scanChats=scanChats??new Func<List<CodexDesktop.Chat>>(desktop.Chats);
        this.historyFirst=historyFirst;
        this.useLocalHistory=useLocalHistory;
        using(var stream=GetType().Assembly.GetManifestResourceStream("CodexActions.xaml"))
            View=(StackPanel)XamlReader.Load(stream);
        B<CheckBox>("MakeTeamDefault").Visibility=offerDefault?Visibility.Visible:Visibility.Collapsed;
        if(prepare!=null) {
            B<TextBlock>("ChoiceHeading").Text="连接团队 Codex";
            B<TextBlock>("ChoiceSummary").Text="使用团队额度。你的个人 Codex 与原有聊天会保留。";
            B<TextBlock>("TeamOrigin").Text=origin;
            B<Border>("OriginCard").Visibility=Visibility.Visible;
            B<Expander>("BindingDetails").Visibility=String.IsNullOrEmpty(binding)?Visibility.Collapsed:Visibility.Visible;
            B<TextBlock>("Binding").Text=binding;
            B<Border>("SeparateChoice").Visibility=Visibility.Collapsed;
            B<TextBlock>("NewDescription").Text="打开独立窗口，从空白聊天开始。";
            B<Button>("CancelChoice").Visibility=Visibility.Visible;
        }
        if(options!=null&&options.Length>0) {
            var picker=B<ComboBox>("TeamGroup");
            picker.ItemsSource=options;
            picker.SelectedIndex=0;
            string label=options[0].CreatesDevice?"GPT 分组":"设备密钥";
            B<TextBlock>("TeamGroupLabel").Text=label;
            System.Windows.Automation.AutomationProperties.SetName(picker,label);
            B<StackPanel>("TeamGroupRow").Visibility=Visibility.Visible;
        }
        if(useLocalHistory) {
            B<Button>("NewChat").Content="打开团队 Codex";
            B<TextBlock>("NewTitle").Text="继续本机聊天";
            B<TextBlock>("NewDescription").Text="使用同一份聊天记录。切换时会重开 Codex。";
        }
        B<Button>("CancelChoice").Click+=delegate { Finish(null); };
        B<Button>("NewChat").Click+=async delegate {
            if(await PrepareDesktop("ChoiceStatus")) {
                if(useLocalHistory)await OpenLocalHistory();
                else OpenNew("ChoiceStatus");
            }
        };
        B<Button>("RetryHistory").Click+=async delegate { await ShowHistory(); };
        B<Button>("Separate").Click+=delegate { OpenNew("ChoiceStatus"); };
        B<Button>("ChooseOld").Click+=async delegate { await ShowHistory(); };
        B<TextBox>("Search").TextChanged+=delegate { Filter(); };
        B<ComboBox>("ProjectFilter").SelectionChanged+=delegate { Filter(); };
        B<ListBox>("Chats").SelectionChanged+=delegate(object sender,SelectionChangedEventArgs args) {
            if(showingSelection)return;
            foreach(CodexDesktop.Chat chat in args.RemovedItems)selected.Remove(chat);
            foreach(CodexDesktop.Chat chat in args.AddedItems)selected.Add(chat);
            SyncSelection();
        };
        B<Button>("SelectAll").Click+=delegate {
            if(source==null)return;
            selected.UnionWith(B<ListBox>("Chats").Items.Cast<CodexDesktop.Chat>());
            RestoreVisibleSelection();
            SyncSelection();
        };
        B<Button>("ClearSelection").Click+=delegate {
            selected.Clear();
            RestoreVisibleSelection();
            SyncSelection();
        };
        B<Button>("Cancel").Click+=delegate { Finish(firstImported!=null ? (bool?)true : null); };
        B<Button>("OpenImported").Click+=async delegate { if(firstImported!=null)await OpenImported(firstImported); };
        B<Button>("Copy").Click+=async delegate {
            if(selected.Count>0)await CopySelected();
            else if(await PrepareDesktop("CopyStatus"))OpenNew("CopyStatus");
        };
        SyncSelection();
        if(historyFirst) View.Loaded+=async delegate { if(source==null)await ShowHistory(); };
    }

    internal void Close() { closed=true; }

    internal void Back()
    {
        if(busy)return;
        if(!historyFirst && B<StackPanel>("History").Visibility==Visibility.Visible && firstImported==null) {
            B<StackPanel>("Choices").Visibility=Visibility.Visible;
            B<StackPanel>("History").Visibility=Visibility.Collapsed;
            B<Button>("ChooseOld").Focus();
        } else Finish(firstImported!=null ? (bool?)true : null);
    }

    private T B<T>(string name) where T : FrameworkElement { return (T)View.FindName(name); }

    private void Finish(bool? action)
    {
        if(!busy && Finished!=null)Finished(action);
    }

    private void OpenNew(string status)
    {
        try { desktop.Open(isolated:true); Finish(false); }
        catch(SystemException) {
            Notice(status,"无法打开 Codex。请检查桌面应用是否已安装。");
        }
    }

    private async Task OpenLocalHistory()
    {
        SetBusy(true);
        try {
            await desktop.OpenWithLocalHistory(text=>Notice("ChoiceStatus",text));
            SetBusy(false);
            Finish(false);
        } catch(CodexSetupException error) {
            Notice("ChoiceStatus",error.Message);
        } catch(SystemException) {
            Notice("ChoiceStatus","无法切换本机聊天。请检查 Codex 已退出、聊天目录可写，再重试。");
        } finally {SetBusy(false);}
    }

    private async Task OpenImported(string id)
    {
        B<Button>("OpenImported").Visibility=Visibility.Visible;
        B<Button>("Cancel").Content="完成";
        SetBusy(true);
        Notice("CopyStatus","正在打开已导入的聊天…");
        try {
            await Task.Run(()=>desktop.Open(id));
            SetBusy(false);
            Notice("CopyStatus",null);
            Finish(true);
        } catch(SystemException) {
            SetBusy(false);
            Notice("CopyStatus","暂时无法打开已导入的聊天。请重试「打开已导入聊天」。");
        }
    }

    private async Task<bool> PrepareDesktop(string status)
    {
        if(busy||closed)return false;
        if(desktop!=null)return true;
        SetBusy(true);
        Notice(status,"正在连接团队服务…");
        try {
            desktop=await prepare(B<ComboBox>("TeamGroup").SelectedItem as Sub2QuotaApi.CodexOption);
        }
        catch(CodexSetupException error) {
            Notice(status,error.Message);
            return false;
        }
        catch(System.Net.Http.HttpRequestException) {
            Notice(status,"暂时无法连接团队服务。请检查网络后在当前页面重试。");
            return false;
        }
        catch(TaskCanceledException) {
            Notice(status,"连接团队服务超时。请在当前页面重试。");
            return false;
        }
        catch(System.IO.IOException) {
            Notice(status,"无法读取或写入本机 Codex 配置。请检查目录权限后重试。");
            return false;
        }
        catch(Exception error) {
            if(PreparationFailed!=null)PreparationFailed(error);
            return false;
        } finally { SetBusy(false); }
        Notice(status,desktop==null?"无法连接团队 Codex。":null);
        return !closed && desktop!=null;
    }

    private async Task ShowHistory()
    {
        if(busy || closed)return;
        B<StackPanel>("Choices").Visibility=Visibility.Collapsed;
        B<StackPanel>("History").Visibility=Visibility.Visible;
        if(source==null) {
            B<Button>("RetryHistory").Visibility=Visibility.Collapsed;
            Notice("ListStatus","正在读取本机聊天…");
            SetBusy(true);
            try { SetHistory(await Task.Run(scanChats)); }
            catch(CodexSetupException error) {
                Notice("ListStatus",error.Message);
                B<Button>("RetryHistory").Visibility=Visibility.Visible;
            }
            catch(SystemException) {
                Notice("ListStatus","暂时无法读取本机聊天。");
                B<Button>("RetryHistory").Visibility=Visibility.Visible;
            }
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
        var filtered=source.Where(chat=>chat.Matches(text) &&
            (folder==null || String.Equals(chat.ProjectDirectory,folder,StringComparison.OrdinalIgnoreCase))).ToList();
        if(matches==null||!matches.SequenceEqual(filtered)) {
            matches=filtered;
            showingSelection=true;
            try {
                B<ListBox>("Chats").ItemsSource=matches;
                RestoreVisibleSelection();
            } finally { showingSelection=false; }
        }
        Notice("ListStatus",source.Count==0?"这台电脑还没有可续聊的 Codex 聊天。":
            matches.Count==0?"没有符合当前筛选条件的聊天。":null);
        SyncSelection();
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

    private void SyncSelection()
    {
        var copy=B<Button>("Copy");
        copy.IsEnabled=!busy;
        copy.Content=selected.Count>0 ? "导入并续聊（"+selected.Count+" 条）" : "打开新窗口";
        var list=B<ListBox>("Chats");
        int visibleSelected=list.SelectedItems.Count;
        int hiddenSelected=selected.Count-visibleSelected;
        B<TextBlock>("SelectionCount").Text="当前 "+list.Items.Count+" 条 · 已选 "+selected.Count+" 条"+
            (hiddenSelected>0?"（"+hiddenSelected+" 条不在当前结果）":"");
        B<Button>("SelectAll").IsEnabled=!busy && visibleSelected<list.Items.Count;
        B<Button>("ClearSelection").IsEnabled=!busy && selected.Count>0;
    }

    private void SetBusy(bool value)
    {
        busy=value;
        B<TextBox>("Search").IsEnabled=B<ComboBox>("ProjectFilter").IsEnabled=B<ListBox>("Chats").IsEnabled=B<Button>("Cancel").IsEnabled=!value;
        B<ComboBox>("TeamGroup").IsEnabled=!value&&desktop==null;
        B<Button>("NewChat").IsEnabled=B<Button>("ChooseOld").IsEnabled=B<Button>("Separate").IsEnabled=B<Button>("CancelChoice").IsEnabled=!value;
        B<Button>("RetryHistory").IsEnabled=!value;
        B<Button>("OpenImported").IsEnabled=!value;
        SyncSelection();
    }

    private async Task CopySelected()
    {
        if(busy || selected.Count==0)return;
        var requested=source.Where(chat=>selected.Contains(chat)).ToList();
        if(!await PrepareDesktop("CopyStatus"))return;
        Notice("CopyStatus","正在导入所选聊天…");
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
            SyncSelection();
            if(result.First!=null && result.Failed.Count==0) {
                await OpenImported(result.First);
                return;
            }
            string summary="已导入 "+(result.Created+result.Existing)+" / "+requested.Count+" 条。";
            if(result.FailureReasons.Count>0)summary+=" "+String.Join(" ",result.FailureReasons);
            if(result.Failed.Count>0)summary+=" 未完成的聊天仍处于勾选状态。";
            if(firstImported!=null)B<Button>("Cancel").Content="完成";
            Notice("CopyStatus",summary);
            B<Button>("OpenImported").Visibility=firstImported==null?Visibility.Collapsed:Visibility.Visible;
        } catch(SystemException) {
            Notice("CopyStatus","导入未完成，可以重试。已导入的聊天会继续沿用。");
            SetBusy(false);
            SyncSelection();
        }
    }

    private void Notice(string name,string text)
    {
        var label=B<TextBlock>(name);
        label.Text=text;
        label.Visibility=String.IsNullOrEmpty(text)?Visibility.Collapsed:Visibility.Visible;
    }
}
