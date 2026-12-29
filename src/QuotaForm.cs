using System;
using System.Windows.Forms;
using System.Threading;
using System.Threading.Tasks;

internal static class Theme
{
    internal static string Time(string value){DateTimeOffset parsed;return DateTimeOffset.TryParse(value,out parsed)?parsed.ToLocalTime().ToString("MM-dd HH:mm"):"未知";}
}

// The hidden WinForms host retains the existing tray message loop and commands.
internal sealed class QuotaForm : Form
{
    private QuotaPopup popup;
    private string status;
    private string taskbarStatus;
    private bool statusError;
    private string codexStatus;
    private int codexStatusVersion;
    private bool codexStatusError,codexBusy,codexCancelable,deviceRecovery,teamWelcome;
    private CodexRunMode codexRunMode=CodexRunMode.Stopped;
    private System.Collections.Generic.List<OfficialAccountSlot> officialAccounts=new System.Collections.Generic.List<OfficialAccountSlot>();
    private string availableUpdateVersion,updateStatusMessage;
    private bool checkingUpdate,updatingApp;
    private int? updateProgressPercent;
    internal bool PopupInitialized {get{return popup!=null;}}
    internal string ServerDraft {get{return popup==null?"":popup.ServerDraft;}}
    internal bool AllowClose;
    internal event EventHandler RefreshRequested,ConfigureRequested,PinRequested,ExitRequested,NotesChanged;
    internal event Action<int> ModeRequested;
    internal event Action<string> AccountSelected;
    internal event Action<string> PreferAccountRequested;
    internal event Action<string,bool> KeySaveRequested;
    internal event Action<int,long> CodexSetupRequested;
    internal event Action PersonalCodexRequested,Sub2CodexRequested,CodexHistoryRequested,EnableBrowserConnectionRequested;
    internal event Action<string> OfficialAccountSwitchRequested,RemoveOfficialAccountRequested;
    internal event Action AddOfficialAccountRequested,RefreshOfficialAccountsRequested;
    internal event Action OfficialDeviceLoginRequested,OpenLegacyHistoryRequested,OpenIndependentChatRequested,RecoverHistoryRequested,RebindDeviceRequested,OpenTeamCliRequested;
    internal event Action OpenDefaultCodexRequested,ConfigureCodexAddressRequested;
    internal event Action CancelCodexRequested;
    internal event Action StartTeamSetupRequested;
    internal event Action CheckUpdateRequested,InstallUpdateRequested,OpenDownloadPageRequested;
    internal event Action<bool> DefaultCodexChanged;
    internal Func<string,bool> ReuseSub2Session;
    internal Func<string,string,string,string,CancellationToken,Task<string>> AuthenticateSub2;
    internal event EventHandler PopupCreated;
    internal event Action TaskbarCreated;
    internal event Action<bool> PopupVisibilityChanged;
    internal event Action<bool> StartupRequested;
    internal event Action ProxySettingChanged;
    internal QuotaForm()
    {
        Text=Brand.WindowTitle;ShowInTaskbar=false;
    }
    private void EnsurePopup()
    {
        if(popup!=null)return;
        popup=new QuotaPopup();
        popup.OpenLegacyHistoryRequested+=delegate {if(OpenLegacyHistoryRequested!=null)OpenLegacyHistoryRequested();};
        popup.OpenIndependentChatRequested+=delegate {if(OpenIndependentChatRequested!=null)OpenIndependentChatRequested();};
        popup.RecoverHistoryRequested+=delegate {if(RecoverHistoryRequested!=null)RecoverHistoryRequested();};
        popup.RebindDeviceRequested+=delegate {if(RebindDeviceRequested!=null)RebindDeviceRequested();};
        popup.OpenTeamCliRequested+=delegate {if(OpenTeamCliRequested!=null)OpenTeamCliRequested();};
        popup.PersonalCodexRequested+=delegate {if(PersonalCodexRequested!=null)PersonalCodexRequested();};
        popup.OfficialAccountSwitchRequested+=delegate(string slotId) {if(OfficialAccountSwitchRequested!=null)OfficialAccountSwitchRequested(slotId);};
        popup.AddOfficialAccountRequested+=delegate {if(AddOfficialAccountRequested!=null)AddOfficialAccountRequested();};
        popup.RemoveOfficialAccountRequested+=delegate(string slotId) {if(RemoveOfficialAccountRequested!=null)RemoveOfficialAccountRequested(slotId);};
        popup.RefreshOfficialAccountsRequested+=delegate {if(RefreshOfficialAccountsRequested!=null)RefreshOfficialAccountsRequested();};
        popup.OfficialDeviceLoginRequested+=delegate {if(OfficialDeviceLoginRequested!=null)OfficialDeviceLoginRequested();};
        popup.Sub2CodexRequested+=delegate {if(Sub2CodexRequested!=null)Sub2CodexRequested();};
        popup.CodexHistoryRequested+=delegate {if(CodexHistoryRequested!=null)CodexHistoryRequested();};
        popup.EnableBrowserConnectionRequested+=delegate {if(EnableBrowserConnectionRequested!=null)EnableBrowserConnectionRequested();};
        popup.OpenDefaultCodexRequested+=delegate {if(OpenDefaultCodexRequested!=null)OpenDefaultCodexRequested();};
        popup.CancelCodexRequested+=delegate {if(CancelCodexRequested!=null)CancelCodexRequested();};
        popup.CheckUpdateRequested+=delegate {if(CheckUpdateRequested!=null)CheckUpdateRequested();};
        popup.InstallUpdateRequested+=delegate {if(InstallUpdateRequested!=null)InstallUpdateRequested();};
        popup.OpenDownloadPageRequested+=delegate {if(OpenDownloadPageRequested!=null)OpenDownloadPageRequested();};
        popup.DefaultCodexChanged+=delegate(bool team) {if(DefaultCodexChanged!=null)DefaultCodexChanged(team);};
        popup.ReuseSub2Session=ReuseSub2Session;
        popup.AuthenticateSub2=AuthenticateSub2;
        popup.RefreshRequested+=delegate {if(RefreshRequested!=null)RefreshRequested(this,EventArgs.Empty);};
        popup.ConfigureRequested+=delegate {if(ConfigureRequested!=null)ConfigureRequested(this,EventArgs.Empty);};
        popup.PinRequested+=delegate {if(PinRequested!=null)PinRequested(this,EventArgs.Empty);};
        popup.NotesChanged+=delegate {if(NotesChanged!=null)NotesChanged(this,EventArgs.Empty);};
        popup.ModeRequested+=delegate(int value){if(ModeRequested!=null)ModeRequested(value);};
        popup.AccountSelected+=delegate(string alias){if(AccountSelected!=null)AccountSelected(alias);};
        popup.PreferAccountRequested+=delegate(string alias){if(PreferAccountRequested!=null)PreferAccountRequested(alias);};
        popup.KeySaveRequested+=delegate(string value,bool sub2){if(KeySaveRequested!=null)KeySaveRequested(value,sub2);};
        popup.StartupRequested+=delegate(bool value){if(StartupRequested!=null)StartupRequested(value);};
        popup.ProxySettingChanged+=delegate {if(ProxySettingChanged!=null)ProxySettingChanged();};
        popup.IsVisibleChanged+=delegate {if(PopupVisibilityChanged!=null)PopupVisibilityChanged(popup!=null&&popup.IsVisible);};
        if(PopupCreated!=null)PopupCreated(this,EventArgs.Empty);
        if(status!=null)popup.SetStatus(status,statusError);
        popup.SetTaskbarStatus(taskbarStatus);
        popup.SetCodexStatus(codexStatus,codexStatusError);
        popup.SetCodexBusy(codexBusy);
        popup.SetCodexCancelable(codexCancelable);
        popup.SetDeviceRecovery(deviceRecovery);
        popup.SetTeamWelcome(teamWelcome);
        popup.SetCodexRunMode(codexRunMode);
        popup.SetCatalogStatus(catalogStatus);
        popup.SetOfficialAccounts(officialAccounts);
        popup.SetUpdateState(availableUpdateVersion,checkingUpdate,updateStatusMessage,updatingApp,updateProgressPercent);
    }
    internal void ShowSettings(){EnsurePopup();popup.ShowSettings();}
    internal void ShowHistory(){EnsurePopup();popup.ShowHistory();}
    internal void ShowSwitchCockpit(SwitchSession session){EnsurePopup();popup.ShowSwitchCockpit(session);}
    internal void RequestConfirmedSwitch(string title,string subtitle,string[] bullets,Action onConfirm){EnsurePopup();popup.ShowPopup();popup.RequestConfirmedSwitch(title,subtitle,bullets,onConfirm);}
    internal void ShowSwitchConfirm(string title,string subtitle,string[] bullets,Action onConfirm){EnsurePopup();popup.ShowSwitchConfirm(title,subtitle,bullets,onConfirm);}
    internal void RefreshVisibleHistory(){if(popup!=null&&popup.IsVisible)popup.RefreshVisibleHistory();}
    internal void ShowPopup(Action rendered=null){
        EnsurePopup();
        if(rendered!=null){
            EventHandler onRendered=null;
            onRendered=delegate {popup.ContentRendered-=onRendered;rendered();};
            popup.ContentRendered+=onRendered;
        }
        popup.ShowPopup();
    }
    internal void TogglePopup(){EnsurePopup();popup.TogglePopup();}
    internal void SetPinned(bool value){if(popup!=null)popup.SetPinned(value);}
    internal void SetStatus(string text,bool error){status=text;statusError=error;if(popup!=null)popup.SetStatus(text,error);}
    internal void SetReadFeedback(string text){if(popup!=null)popup.SetReadFeedback(text);}
    internal void SetCodexStatus(string text,bool error=false){codexStatusVersion++;codexStatus=text;codexStatusError=error;if(popup!=null)popup.SetCodexStatus(text,error);}
    internal void SetCodexBusy(bool value){
        codexBusy=value;
        if(popup!=null)popup.SetCodexBusy(value);
        if(!value&&!codexStatusError&&!String.IsNullOrEmpty(codexStatus))ExpireCodexStatus(codexStatusVersion);
    }
    private async void ExpireCodexStatus(int version){
        await Task.Delay(TimeSpan.FromSeconds(4));
        if(!IsDisposed&&!codexBusy&&version==codexStatusVersion)SetCodexStatus(null);
    }
    internal void SetDeviceRecovery(bool value){deviceRecovery=value;if(popup!=null)popup.SetDeviceRecovery(value);}
    internal void SetCodexCancelable(bool value){codexCancelable=value;if(popup!=null)popup.SetCodexCancelable(value);}
    internal void SetTeamWelcome(bool value){teamWelcome=value;if(popup!=null)popup.SetTeamWelcome(value);}
    private string catalogStatus;
    internal void SetCatalogStatus(string text){catalogStatus=text;if(popup!=null)popup.SetCatalogStatus(text);}
    internal void SetCodexRunMode(CodexRunMode mode){codexRunMode=mode;if(popup!=null)popup.SetCodexRunMode(mode);}
    internal void SetOfficialAccounts(System.Collections.Generic.List<OfficialAccountSlot> slots){
        officialAccounts=slots??new System.Collections.Generic.List<OfficialAccountSlot>();
        if(popup!=null)popup.SetOfficialAccounts(officialAccounts);
    }
    internal void SetUpdateState(string availableVersion,bool checking,string statusMessage,bool updating=false,int? progressPercent=null){
        availableUpdateVersion=availableVersion;checkingUpdate=checking;updateStatusMessage=statusMessage;updatingApp=updating;updateProgressPercent=progressPercent;
        if(popup!=null)popup.SetUpdateState(availableVersion,checking,statusMessage,updating,progressPercent);
    }
    internal void SetBusy(bool value){if(popup!=null)popup.SetBusy(value);}
    internal void ClearAccounts(){status=null;if(popup!=null)popup.ClearData();}
    internal void ShowAccounts(QuotaResult data,string primaryAlias){status=null;if(popup!=null)popup.SetAccounts(data,primaryAlias);}
    internal void SetPrimaryAlias(string alias){if(popup!=null)popup.SetPrimary(alias);}
    internal void SetDisplayMode(int value){if(popup!=null)popup.SetMode(value);}
    internal void SetTaskbarStatus(string value){taskbarStatus=value;if(popup!=null)popup.SetTaskbarStatus(value);}
    internal void SetSource(string sub2Server, bool signedIn, string key) {
        if(sub2Server==null||!signedIn){SetDeviceRecovery(false);SetTeamWelcome(false);}
        if(popup!=null)popup.SetSource(sub2Server,signedIn,key);
    }
    internal void SetDefaultCodex(bool team){if(popup!=null)popup.SetDefaultCodex(team);}
    internal void SetKeyLabel(string key){if(popup!=null)popup.SetKeyLabel(key);}
    internal void SetPaused(bool value){if(popup!=null)popup.SetPaused(value);}
    internal void SetStartup(bool value){if(popup!=null)popup.SetStartup(value);}
    internal Task<bool?> ShowCodexEditor(CodexDesktop desktop,bool historyFirst,bool offerDefault=false,
        Func<Sub2QuotaApi.CodexOption,Task<CodexDesktop>> prepare=null,string origin=null,string binding=null,Sub2QuotaApi.CodexOption[] options=null,
        Func<System.Collections.Generic.List<CodexDesktop.Chat>> scanChats=null,bool selectAllHistory=false)
    {EnsurePopup();return popup.ShowCodexEditor(desktop,historyFirst,offerDefault,prepare,origin,binding,options,scanChats,selectAllHistory);}
    internal void ShowKeyEditor(string current,string signInNotice=null,string teamOrigin=null){EnsurePopup();popup.ShowKeyEditor(current,signInNotice,teamOrigin);}
    internal void SetKeyError(string message){if(popup!=null)popup.SetKeyError(message);}
    internal void KeySaved(){if(popup!=null)popup.KeySaved();}
    internal void SuspendPopup(){if(popup!=null){popup.Shutdown();popup=null;if(PopupVisibilityChanged!=null)PopupVisibilityChanged(false);}}
    protected override void WndProc(ref Message message)
    {
        if((uint)message.Msg==Program.ExitMessage){if(ExitRequested!=null)ExitRequested(this,EventArgs.Empty);return;}
        if((uint)message.Msg==Program.ModeMessage){if(ModeRequested!=null)ModeRequested(message.WParam.ToInt32()-1);return;}
        if((uint)message.Msg==Program.ConfigureCodexAddressMessage){if(ConfigureCodexAddressRequested!=null)ConfigureCodexAddressRequested();return;}
        if((uint)message.Msg==Program.OpenDefaultCodexMessage){if(OpenDefaultCodexRequested!=null)OpenDefaultCodexRequested();return;}
        if((uint)message.Msg==Program.StartTeamSetupMessage&&StartTeamSetupRequested!=null){
            BeginInvoke(StartTeamSetupRequested);
            message.Result=new IntPtr(1);
            return;
        }
        if((uint)message.Msg==Program.CodexSetupMessage){
            long id=message.WParam.ToInt64();
            long member=message.LParam.ToInt64();
            if(id>0&&id<=Int32.MaxValue&&member>0&&CodexSetupRequested!=null){
#if QUOTA_FIXTURE
                System.IO.Directory.CreateDirectory(Brand.LocalData);
                System.IO.File.WriteAllText(System.IO.Path.Combine(Brand.LocalData,"handoff.txt"),id+":"+member);
#endif
                CodexSetupRequested((int)id,member);
            }
            return;
        }
        if((uint)message.Msg==Program.ShowMessage){ShowPopup();return;}
        if(Program.TaskbarCreatedMessage!=0&&(uint)message.Msg==Program.TaskbarCreatedMessage&&TaskbarCreated!=null)TaskbarCreated();
        base.WndProc(ref message);
    }
    protected override void OnFormClosed(FormClosedEventArgs e){SuspendPopup();base.OnFormClosed(e);}
    protected override void Dispose(bool disposing){if(disposing)SuspendPopup();base.Dispose(disposing);}
}

