using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using System.Web.Script.Serialization;

internal sealed class QuotaPopup : Window
{
    [StructLayout(LayoutKind.Sequential)] private struct WindowPosition {public IntPtr window,after;public int x,y,width,height;public uint flags;}
    [StructLayout(LayoutKind.Sequential)] private struct WindowRect {public int left,top,right,bottom;}
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window,out WindowRect rect);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd,int attribute,out int value,int size);
    private readonly System.Windows.Controls.Border root;
    private bool light,viewportOverride;
    private double scaleFactor=1.0,dockGap=8.0,metricsGap=12.0;
    private double lastWorkW,lastWorkH,lastDpiScale;
    private double lastRailRemaining=-1,lastRailFrozen=-1;
    private readonly PopupEdgeDock edgeDock;
    private readonly HashSet<string> expanded=new HashSet<string>();
    private QuotaResult data;
    private string selected,noteAlias;
    // WM_SIZE can update Height's base value mid-animation; retain the content target.
    private double desiredHeight=double.NaN,openingHeight=double.NaN;
    private bool resizing,resizeQueued,userPositioned;
    private int resizeBottom,resizeTop,resizeLift;
    private bool closing,editingKey,paused;
    private int lastAutoDismissTick;
    private double scrollTarget=-1;
    private bool smoothScrolling;
    private System.Diagnostics.Stopwatch smoothScrollClock;
    private double smoothScrollLastMs;
    private bool busy;
    internal event EventHandler RefreshRequested,ConfigureRequested,PinRequested,NotesChanged;
    internal event Action<bool> ProxySettingChanged;
    internal event Action<int> ModeRequested;
    internal event Action<string> AccountSelected;
    internal event Action<string> PreferAccountRequested;
    internal event Action<string,bool> KeySaveRequested;
    private CodexActions codexActions;
    private TaskCompletionSource<bool?> codexResult;
    internal event Action PersonalCodexRequested,Sub2CodexRequested,CodexHistoryRequested,EnableBrowserConnectionRequested;
    internal event Action<string> OfficialAccountSwitchRequested,RemoveOfficialAccountRequested;
    internal event Action AddOfficialAccountRequested,RefreshOfficialAccountsRequested;
    internal event Action OfficialDeviceLoginRequested,OpenLegacyHistoryRequested,OpenIndependentChatRequested,RecoverHistoryRequested,RebindDeviceRequested,OpenTeamCliRequested;
    internal event Action OpenDefaultCodexRequested;
    internal event Action CancelCodexRequested;
    internal event Action CheckUpdateRequested,InstallUpdateRequested,OpenDownloadPageRequested;
    internal event Action<bool> DefaultCodexChanged;
    private CodexRunMode codexRunMode=CodexRunMode.Stopped;
    private List<OfficialAccountSlot> officialAccounts=new List<OfficialAccountSlot>();
    private string selectedOfficialSlotId;
    private bool otherAccountsAutoExpanded;
    private string availableUpdateVersion;
    private string connectionSignInNotice;
    internal Func<string,bool> ReuseSub2Session;
    internal Func<string,CancellationToken,Task<bool>> DetectSub2;
    internal Func<string,string,string,string,CancellationToken,Task<string>> AuthenticateSub2;
    private enum ConnectionStep { Address, Cpa, Sub2, Verification }
    private ConnectionStep connectionStep;
    private CancellationTokenSource connectionRequest;
    private string challenge;
    internal event Action<bool> StartupRequested;
    private Action pendingSwitchAction;
    private bool confirmOpen;
    private SwitchSession cockpitSession;
    private System.Windows.Threading.DispatcherTimer cockpitTimer;
    private bool cockpitAutoExpandedFailure;
    private bool cockpitSpinning;
    private bool sourceConnected;
    private bool suppressingComboSync;

    internal QuotaPopup():this(null) {}
    internal QuotaPopup(Func<bool> dockAnimation)
    {
        Title=Brand.QuotaTitle;Width=345;Height=340;SizeToContent=SizeToContent.Manual;
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;ShowInTaskbar=false;
        WindowStartupLocation=WindowStartupLocation.Manual;Background=Brushes.Transparent;
        FontFamily=UiFonts.Popup;
        ApplyPalette(ReadLightTheme());
        SyncAdaptiveScaleFromScreen();
        using(var stream=GetType().Assembly.GetManifestResourceStream("QuotaPopup.xaml"))root=(System.Windows.Controls.Border)XamlReader.Load(stream);
        Content=root;
        edgeDock=new PopupEdgeDock(this,delegate {return busy||editingKey||confirmOpen||codexActions!=null||(cockpitSession!=null&&cockpitSession.State==SwitchRunState.Running)||IsMouseCaptureWithin||B<StackPanel>("SettingsPage").Visibility==Visibility.Visible||B<StackPanel>("HistoryPage").Visibility==Visibility.Visible||B<StackPanel>("SwitchCockpitPage").Visibility==Visibility.Visible;},delegate {return B<CheckBox>("PinSetting").IsChecked==true;},Resource("Accent"),dockAnimation);
        B<CheckBox>("EdgeSetting").IsChecked=edgeDock.Enabled;
        B<CheckBox>("EdgeSetting").Click+=delegate {edgeDock.SetEnabled(B<CheckBox>("EdgeSetting").IsChecked==true);};
        B<CheckBox>("ConfirmSwitchSetting").IsChecked=!ServiceEndpoint.SkipCodexSwitchConfirm;
        B<CheckBox>("ConfirmSwitchSetting").Click+=delegate {try{ServiceEndpoint.SkipCodexSwitchConfirm=B<CheckBox>("ConfirmSwitchSetting").IsChecked!=true;}catch(SystemException){}};
        B<CheckBox>("UseSystemProxySetting").IsChecked=ServiceEndpoint.UseSystemProxy;
        if(Brand.MemberOnly) B<CheckBox>("UseSystemProxySetting").Visibility=Visibility.Collapsed;
        if(Brand.CpaOnly) {
            B<Border>("SwitchboxMark").Visibility=Visibility.Collapsed;
            var appMark=B<System.Windows.Controls.Image>("CpaAppMark");
            appMark.Source=LoadEmbeddedAppIcon();
            appMark.Visibility=appMark.Source!=null?Visibility.Visible:Visibility.Collapsed;
            var teamBtn=B<Button>("TeamSetupButton");
            teamBtn.Style=(Style)root.Resources["LaunchTileButton"];
            teamBtn.SetResourceReference(Button.PaddingProperty,"LaunchTilePadding");
            teamBtn.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            B<StackPanel>("TeamSetupDefaultContent").Visibility=Visibility.Collapsed;
            B<DockPanel>("CpaSetupTileContent").Visibility=Visibility.Visible;
            B<Button>("EnableBrowserConnection").Visibility=Visibility.Collapsed;
        }
        B<CheckBox>("UseSystemProxySetting").Click+=delegate {
            bool enabled=B<CheckBox>("UseSystemProxySetting").IsChecked==true;
            try{ServiceEndpoint.UseSystemProxy=enabled;}catch(SystemException){}
            if(ProxySettingChanged!=null)ProxySettingChanged(enabled);
            SetSettingsNotice(enabled?"已开启系统网络代理。":"已关闭助手的系统代理。TUN 或 VPN 仍可能生效。");
        };
        if(Brand.CpaOnly) {
            B<StackPanel>("CpaNetworkPanel").Visibility=Visibility.Visible;
            B<StackPanel>("CpaSpeedPanel").IsVisibleChanged+=delegate { RefreshCpaSpeed(); };
            B<CheckBox>("CpaFastSetting").Click+=delegate { RefreshCpaSpeed(true); };
            B<Button>("CpaMotionCheck").Click+=delegate {
                RefreshCpaSpeed();
                var resultLabel=B<TextBlock>("CpaMotionResult");
                try {
                    string path=Path.Combine(CodexConnection.Home(),"config.toml");
                    string config=File.Exists(path) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0 ? File.ReadAllText(path) : "";
                    resultLabel.Text=CodexConnection.MotionHint(config,SystemParameters.ClientAreaAnimation);
                } catch(SystemException) {resultLabel.Text="无法读取动效设置，请在 Codex 外观设置中检查。";}
            };
            var check=B<Button>("CpaNetworkCheck");
            var result=B<TextBlock>("CpaNetworkResult");
            result.Text=CpaRoutes.Alternate(ServiceEndpoint.Current)==null?"仅检测服务入口，不发送密钥或聊天内容。":
                "自动选路已启用。切换 Codex 时可使用同一服务的备用入口，线路偏好保留 15 分钟。自检不发送密钥。";
            check.Click+=async delegate {
                check.IsEnabled=false;
                try {
                    string origin=ServiceEndpoint.Current;
                    if(String.IsNullOrEmpty(origin)){result.Text="请先设置 CPA 服务地址。";return;}
                    result.Text="正在检查线路可用性…";
                    var handler=ServiceEndpoint.CreateHttpHandler();
                    string route=handler.UseProxy?"跟随系统代理":"不使用系统代理";
                    string summary=await Task.Run(async delegate {
                        string alt=CpaRoutes.Alternate(origin);
                        if(alt==null)return CpaNetwork.TunnelHint()+"\n"+await CpaNetwork.CheckAsync(origin,handler,new WinHttpReadHandler(handler.UseProxy));
                        var other=ServiceEndpoint.CreateHttpHandler();
                        bool backup=CpaRoutes.PreferAlternate(handler.UseProxy);
                        var checks=await Task.WhenAll(
                            CpaNetwork.CheckAsync(origin,handler,new WinHttpReadHandler(handler.UseProxy)),
                            CpaNetwork.CheckAsync(alt,other,new WinHttpReadHandler(other.UseProxy)));
                        return CpaNetwork.TunnelHint()+"\n下次优先尝试"+(backup?"备用线路":"主线路")+
                            "\n主线路 "+checks[0]+"\n备用线路 "+checks[1];
                    });
                    result.Text=route+" · "+summary;
                } catch(SystemException) { result.Text="检测未完成，请核对服务地址和网络设置。"; }
                finally {check.IsEnabled=true;}
            };
        }
        B<TextBlock>("SettingsVersionText").Text="当前版本 v"+UiFonts.AppVersion;
        B<TextBlock>("UpdateStatusText").Text="点击右侧检查最新版本";
        B<TextBlock>("CockpitPathHint").MouseLeftButtonUp+=delegate {OpenCodexHomeFolder();};
        B<ScrollViewer>("PageScroll").ScrollChanged+=delegate(object sender,ScrollChangedEventArgs e){
            if(e.OriginalSource!=sender||e.ExtentHeightChange==0||resizeQueued)return;
            resizeQueued=true;
            Dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(delegate {resizeQueued=false;if(!closing)MeasurePopup();}));
        };
        B<ScrollViewer>("PageScroll").PreviewMouseWheel+=OnSmoothMouseWheel;
        TextOptions.SetTextFormattingMode(root,TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(root,TextRenderingMode.Auto);
        TextOptions.SetTextHintingMode(root,TextHintingMode.Fixed);
        UseLayoutRounding=true;
        root.AddHandler(Expander.ExpandedEvent,new RoutedEventHandler(OnExpanderExpanded));
        root.AddHandler(Expander.CollapsedEvent,new RoutedEventHandler(OnExpanderCollapsed));
        root.AddHandler(Expander.LoadedEvent,new RoutedEventHandler(OnExpanderLoaded));
        root.AddHandler(System.Windows.Controls.Primitives.ToggleButton.CheckedEvent,new RoutedEventHandler(OnCheckBoxChecked));
        root.AddHandler(System.Windows.Controls.Primitives.ToggleButton.UncheckedEvent,new RoutedEventHandler(OnCheckBoxUnchecked));
        B<Button>("CloseButton").Click+=delegate {DismissPopup();};
        B<Button>("SettingsButton").Click+=delegate {Settings(true);};
        B<Button>("CodexStatusLink").Click+=delegate {if(cockpitSession!=null)ShowSwitchCockpit(cockpitSession);else Settings(true);};
        B<Button>("ViewSwitchCockpit").Click+=delegate {if(cockpitSession!=null)ShowSwitchCockpit(cockpitSession);};
        B<Button>("TeamWelcome").Click+=delegate {SetTeamWelcome(false);Settings(true);};
        B<Button>("CancelCodex").Click+=delegate {if(CancelCodexRequested!=null)CancelCodexRequested();};
        B<Button>("HomeCancelCodex").Click+=delegate {if(CancelCodexRequested!=null)CancelCodexRequested();};
        B<Button>("PendingHistoryLink").Click+=delegate {ShowHistory();};
        B<Button>("UpdateAvailableBanner").Click+=delegate {if(InstallUpdateRequested!=null)InstallUpdateRequested();};
        B<Button>("CheckUpdateButton").Click+=delegate {
            if(!string.IsNullOrEmpty(availableUpdateVersion)){if(InstallUpdateRequested!=null)InstallUpdateRequested();}
            else if(CheckUpdateRequested!=null)CheckUpdateRequested();
        };
        B<Button>("ConnectButton").Click+=delegate {
            if (ConfigureRequested!=null) ConfigureRequested(this,EventArgs.Empty);
        };
        B<Button>("TeamSetupButton").Click+=delegate {
            bool team=sub2Mode;
            RequestConfirmedSwitch(team?"确认切换到团队 Codex":"确认切换到 CPA Codex",
                team?"使用团队周期额度运行 Codex 桌面应用":"使用 CPA 密钥与代理配置运行 Codex",
                new[]{SwitchQuitBullet(true),
                    team?"写入官方格式配置与团队密钥（备份官方登录态，历史零改写）":"写入官方格式配置与 CPA 密钥（备份官方登录态，历史零改写）",
                    team?"与官方 Codex 共用同一套历史记录，随时可一键切回官方":"与官方 Codex 共用同一套历史记录，随时可一键切回官方"},
                delegate {if(Sub2CodexRequested!=null)Sub2CodexRequested();});
        };
        B<Button>("CodexHistoryButton").Click+=delegate {ShowHistory();};
        B<Button>("CopyLegacyHistory").Click+=delegate {if(CodexHistoryRequested!=null)CodexHistoryRequested();};
        B<Button>("OpenLegacyHistory").Click+=delegate {if(OpenLegacyHistoryRequested!=null)OpenLegacyHistoryRequested();};
        B<Button>("OpenIndependentChat").Click+=delegate {if(OpenIndependentChatRequested!=null)OpenIndependentChatRequested();};
        B<Button>("RecoverHistory").Click+=delegate {if(RecoverHistoryRequested!=null)RecoverHistoryRequested();};
        B<Button>("RebindDevice").Click+=delegate {if(RebindDeviceRequested!=null)RebindDeviceRequested();};
        B<Button>("OpenTeamCli").Click+=delegate {if(OpenTeamCliRequested!=null)OpenTeamCliRequested();};
        B<Button>("OfficialCodexButton").Click+=delegate {
            var chosen=SelectedOfficialSlot();
            string sub=chosen!=null?("一键切回已保存账号："+chosen.Label+"（免重登）"):"使用个人 ChatGPT 账号登录并启动";
            string detail=chosen!=null?("恢复官方配置与「"+chosen.Label+"」的本地登录态，免浏览器重新登录，历史记录无缝共用"):"恢复官方配置与原有官方登录态，历史记录零改写无缝共用";
            RequestConfirmedSwitch("确认切换到官方 Codex",sub,
                new[]{SwitchQuitBullet(false),detail,"切换后实时展示进程，异常时给出排查指引"},
                delegate {
                    if(chosen!=null&&OfficialAccountSwitchRequested!=null)OfficialAccountSwitchRequested(chosen.Id);
                    else if(PersonalCodexRequested!=null)PersonalCodexRequested();
                });
        };
        B<ComboBox>("OfficialAccountCombo").SelectionChanged+=delegate {
            if(suppressingComboSync)return;
            int idx=B<ComboBox>("OfficialAccountCombo").SelectedIndex;
            selectedOfficialSlotId=(idx>=0&&idx<officialAccounts.Count)?officialAccounts[idx].Id:null;
            UpdateOfficialAccountSummary();
        };
        B<Button>("AddOfficialAccountButton").Click+=delegate {
            RequestConfirmedSwitch("登录新的官方 ChatGPT 账号","保留全部已保存账号，打开官方 Codex 进行新账号登录",
                new[]{SwitchQuitBullet(false),"自动保存当前官方登录态（如有），不会丢失已有账号","清空当前活动登录并打开官方 Codex，登录后自动归档"},
                delegate {if(AddOfficialAccountRequested!=null)AddOfficialAccountRequested();});
        };
        B<Button>("RemoveOfficialAccountButton").Click+=delegate {
            var chosen=SelectedOfficialSlot();
            if(chosen!=null&&RemoveOfficialAccountRequested!=null)RemoveOfficialAccountRequested(chosen.Id);
        };
        B<Button>("HomeRoutingAction").Click+=delegate {
            if(busy||data==null||data.selection==null||PreferAccountRequested==null)return;
            var a=MainAccount;
            if(a==null)return;
            bool isPinned=data.selection.mode=="manual"&&data.selection.alias==a.alias;
            if(isPinned)PreferAccountRequested(null);
            else if(AccountPresentation.Usable(a))PreferAccountRequested(a.alias);
        };
        B<Button>("OfficialDeviceLoginButton").Click+=delegate {
            RequestConfirmedSwitch("确认切换到官方 Codex（设备码）","切换官方配置并在终端完成 ChatGPT 设备码登录",
                new[]{SwitchQuitBullet(false),"备份当前聊天目录并切回官方配置","随后启动终端等待你完成设备码授权"},
                delegate {if(OfficialDeviceLoginRequested!=null)OfficialDeviceLoginRequested();});
        };
        B<Button>("ConfirmCancelButton").Click+=delegate {CloseSwitchConfirm();};
        B<Border>("SwitchConfirmScrim").MouseLeftButtonDown+=delegate {CloseSwitchConfirm();};
        B<Button>("ConfirmProceedButton").Click+=delegate {ConfirmProceedSwitch();};
        B<Button>("CockpitCancelButton").Click+=delegate {if(CancelCodexRequested!=null)CancelCodexRequested();};
        B<Button>("CockpitRetryButton").Click+=delegate {if(cockpitSession!=null&&cockpitSession.RetryAction!=null)cockpitSession.RetryAction();};
        B<Button>("CockpitDoneButton").Click+=delegate {Settings(false);};
        B<Button>("CockpitBackSettingsButton").Click+=delegate {Settings(true);};
        B<Button>("CockpitCopyLogButton").Click+=delegate {CopyCockpitDiagnostics();};
        B<Button>("CockpitDownloadCodexButton").Click+=delegate {if(OpenDownloadPageRequested!=null)OpenDownloadPageRequested();};
        B<Button>("CockpitRebindButton").Click+=delegate {if(RebindDeviceRequested!=null)RebindDeviceRequested();};
        B<Button>("CockpitRecoverButton").Click+=delegate {if(RecoverHistoryRequested!=null)RecoverHistoryRequested();};
        B<Button>("BackButton").Click+=delegate {NavigateBack();};
        B<Button>("RefreshButton").Click+=delegate {if(RefreshRequested!=null)RefreshRequested(this,EventArgs.Empty);};
        B<Button>("ChangeKeyButton").Click+=delegate {if(ConfigureRequested!=null)ConfigureRequested(this,EventArgs.Empty);};
        B<Button>("SaveNoteButton").Click+=delegate {SaveNote();};
        B<TextBox>("NoteInput").KeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Enter){SaveNote();e.Handled=true;}};
        B<Button>("UsePrimaryButton").Click+=delegate {if(MainAccount!=null&&PreferAccountRequested!=null)PreferAccountRequested(MainAccount.alias);};
        B<Button>("AutoRouteButton").Click+=delegate {if(PreferAccountRequested!=null)PreferAccountRequested(null);};
        B<Button>("CancelKeyButton").Click+=delegate {Settings(true);};
        B<Button>("SaveKeyButton").Click+=async delegate {await SubmitConnectionAsync();};
        B<PasswordBox>("KeyInput").PasswordChanged+=delegate {B<TextBlock>("KeyError").Visibility=Visibility.Collapsed;};
        foreach (string name in new[]{"ServerInput","KeyInput","Sub2Email","Sub2Secret"}) {
            B<Control>(name).KeyDown+=async delegate(object sender,KeyEventArgs e) {
                if(e.Key!=Key.Enter)return;
                e.Handled=true;
                await SubmitConnectionAsync();
            };
        }
        B<CheckBox>("PinSetting").Click+=delegate {if(PinRequested!=null)PinRequested(this,EventArgs.Empty);};
        B<CheckBox>("StartupSetting").Click+=delegate {if(StartupRequested!=null)StartupRequested(B<CheckBox>("StartupSetting").IsChecked==true);};
        B<Button>("OpenDefaultCodex").Click+=delegate {
            bool isTeam=B<ComboBox>("DefaultCodex").SelectedIndex==1;
            string proxyLabel=sub2Mode?"团队 Switchbox":"CPA 代理";
            RequestConfirmedSwitch("确认按默认配置打开 Codex",isTeam?"将以"+proxyLabel+"模式启动":"将以官方 ChatGPT 模式启动",
                new[]{SwitchQuitBullet(isTeam),"自动切换至已设定的默认模式并启动窗口","可在进程面板实时查看步骤与排查信息"},
                delegate {if(OpenDefaultCodexRequested!=null)OpenDefaultCodexRequested();});
        };
        B<ComboBox>("DefaultCodex").SelectionChanged+=delegate {if(!suppressingComboSync&&DefaultCodexChanged!=null)DefaultCodexChanged(B<ComboBox>("DefaultCodex").SelectedIndex==1);};
        B<Button>("SaveDefaultCodex").Click+=delegate {if(DefaultCodexChanged!=null)DefaultCodexChanged(B<ComboBox>("DefaultCodex").SelectedIndex==1);};
        B<Button>("EnableBrowserConnection").Click+=delegate {if(EnableBrowserConnectionRequested!=null)EnableBrowserConnectionRequested();};
        B<ComboBox>("DisplayMode").ItemsSource=new[]{"Codex 运行时显示","仅 Codex 在前台时显示","始终显示","Codex 未最小化时显示","隐藏任务栏额度"};
        suppressingComboSync=true;
        try {B<ComboBox>("DisplayMode").SelectedIndex=0;}
        finally {suppressingComboSync=false;}
        B<ComboBox>("DisplayMode").SelectionChanged+=delegate {if(!suppressingComboSync&&ModeRequested!=null)ModeRequested(B<ComboBox>("DisplayMode").SelectedIndex);};
        B<TextBlock>("ServerAddress").Text=string.IsNullOrEmpty(QuotaApi.BaseUrl)?"尚未配置":QuotaApi.BaseUrl;
        PreviewMouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e){
            if(e.LeftButton==MouseButtonState.Pressed&&!confirmOpen&&CanDragFrom(e.OriginalSource as DependencyObject)){e.Handled=true;DragMove();}
        };
        SourceInitialized+=delegate {ApplyMaterial();};
        Microsoft.Win32.SystemEvents.UserPreferenceChanged+=ThemeChanged;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged+=DisplayChanged;
        SizeChanged+=delegate {if(IsVisible&&!Topmost&&!resizing)PositionPopup(false);};
        Deactivated+=delegate {
            if(closing||!IsVisible||!ShowActivated||Topmost||edgeDock.Docked||busy||editingKey||confirmOpen||codexActions!=null||(cockpitSession!=null&&cockpitSession.State==SwitchRunState.Running))return;
            lastAutoDismissTick=Environment.TickCount;
            DismissPopup();
        };
        PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
            if(confirmOpen){
                if(e.Key==Key.Escape){CloseSwitchConfirm();e.Handled=true;}
                return;
            }
            if(e.Key==Key.Escape){
                var mode=B<ComboBox>("DisplayMode");
                var defCodex=B<ComboBox>("DefaultCodex");
                if(mode.IsDropDownOpen)mode.IsDropDownOpen=false;
                else if(defCodex.IsDropDownOpen)defCodex.IsDropDownOpen=false;
                else NavigateBack();
                e.Handled=true;
            }
        };
        IsVisibleChanged+=delegate {if(!IsVisible){ClearOpeningTransition();StopSmoothScroll();CloseSwitchConfirm();cockpitSpinning=false;if(codexActions==null||!codexActions.IsBusy)EndCodex(null,false);resizing=false;if(!double.IsNaN(desiredHeight))Height=desiredHeight;BeginAnimation(HeightProperty,null);ClearKeyDraft();}};
        Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){if(!closing){e.Cancel=true;Hide();}};
        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);
        UpdateOfficialButtonProminence();
        Render();
    }
    private T B<T>(string name) where T:FrameworkElement {return (T)root.FindName(name);}
    private static bool ReadLightTheme()
    {
        return object.Equals(Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","SystemUsesLightTheme",1),1);
    }
    private static ImageSource LoadEmbeddedAppIcon()
    {
        try {
            using(var stream=typeof(QuotaPopup).Assembly.GetManifestResourceStream("QuotaIcon.ico")) {
                if(stream==null)return null;
                var ms=new MemoryStream();
                stream.CopyTo(ms);
                ms.Position=0;
                var decoder=new System.Windows.Media.Imaging.IconBitmapDecoder(
                    ms,
                    System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                    System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                var best=decoder.Frames.OrderByDescending(f=>f.PixelWidth).FirstOrDefault();
                if(best!=null&&best.CanFreeze)best.Freeze();
                return best;
            }
        } catch(SystemException) { return null; }
    }
    private void ApplyPalette(bool value)
    {
        light=value;
        bool fluentBlue=Brand.CpaOnly;
        string[] keys={"Ink","Muted","Card","Stroke","Surface","Hover","Track","Accent","Warning","CheckInk","StatusSurface","Danger","DangerInk","MarkSurface","MarkInk","WarnSurface","DangerSurface","InputSurface","InputStroke","Divider","WindowStroke","PrimaryBorder","PrimaryInk","PrimarySubInk","RowBorder","TrackStroke","StatusBorder","WarnBorder","DangerBorder"};
        string[] colors;
        if(fluentBlue){
            colors=light?new[]{
                "#1F2933","#64748B","#FFFFFF","#E2EAF2","#F6F8FB","#122B79C2","#E4ECF4","#2B79C2","#A85D0C","#FFFFFF","#F0F6FE","#C42B1C","#9B261C","#2B79C2","#FFFFFF","#FBF5EB","#FCF3F2",
                "#F7FAFD","#DCE6F0","#EBF0F5","#D4DFEB","#2B79C2","#FFFFFF","#E4F1FD","#DCE5EF","#D8E3EE","#D4E5F9","#EDD7B4","#F0CBC8"}:
                new[]{
                "#EEF3F8","#9AA8B8","#262B33","#39424E","#1E2228","#227CC4FA","#191E25","#7CC4FA","#F0B45A","#0A1D30","#1C2E42","#F28B82","#F8C7C2","#2C74BC","#FFFFFF","#282014","#2A1919",
                "#1F242C","#384250","#303844","#434E5D","#3683CE","#FFFFFF","#DDF0FF","#3A4351","#29313C","#2E4D6B","#473720","#4A2A28"};
        }else{
            colors=light?new[]{
                "#141715","#5E6660","#FFFFFF","#E3E4DF","#F7F7F5","#141B4D3E","#E1E3DE","#1B4D3E","#A85D0C","#FFFFFF","#EAF2ED","#B83227","#9B261C","#1B4D3E","#D8EFAE","#FBF5EB","#FCF3F2",
                "#F4F5F2","#E2E4DE","#ECEEE9","#D0D3CC","#1B4D3E","#FFFFFF","#DEEFE7","#D9DCD6","#D8DBD5","#CFE0D7","#EDD7B4","#F0CBC8"}:
                new[]{
                "#EDF1EE","#8D9993","#161B19","#29322E","#0D100F","#264EB890","#0C100E","#4EB890","#E8AE52","#071711","#15241E","#EC7A6E","#F6C6C0","#1D4C3C","#D8EFAE","#211C13","#221717",
                "#111614","#2A3430","#212926","#384540","#3D8F73","#F4F8F6","#CBE7DA","#34403B","#242E2A","#253E35","#3D321F","#3E2726"};
        }
        for(int i=0;i<keys.Length;i++)Resources[keys[i]]=Brush(colors[i]);
        UpdateWindowSurface();
        if(fluentBlue){
            Resources["CardSurface"]=light
                ?(Brush)Brush("#FFFFFF")
                :new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#282D36"),
                    (Color)ColorConverter.ConvertFromString("#232830"),
                    new Point(0,0),new Point(0,1));
            Resources["HeroCardSurface"]=light
                ?new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#FFFFFF"),
                    (Color)ColorConverter.ConvertFromString("#F8FBFF"),
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(new GradientStopCollection{
                    new GradientStop((Color)ColorConverter.ConvertFromString("#2B323D"),0.0),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#252B34"),0.55),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#22272F"),1.0)},
                    new Point(0,0),new Point(0,1));
            Resources["CardBorderBrush"]=light
                ?new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#E6EEF6"),
                    (Color)ColorConverter.ConvertFromString("#DAE4F0"),
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(new GradientStopCollection{
                    new GradientStop((Color)ColorConverter.ConvertFromString("#424C5B"),0.0),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#343C48"),0.30),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#2D343F"),1.0)},
                    new Point(0,0),new Point(0,1));
            Resources["HeroCardBorderBrush"]=light
                ?new LinearGradientBrush(new GradientStopCollection{
                    new GradientStop((Color)ColorConverter.ConvertFromString("#E8F0F8"),0.0),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#DCE7F3"),0.82),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#CFDFEE"),1.0)},
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(new GradientStopCollection{
                    new GradientStop((Color)ColorConverter.ConvertFromString("#48596E"),0.0),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#354152"),0.28),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#2C3542"),1.0)},
                    new Point(0,0),new Point(0,1));
            Resources["WindowBorderBrush"]=light
                ?new LinearGradientBrush(new GradientStopCollection{
                    new GradientStop((Color)ColorConverter.ConvertFromString("#FFFFFF"),0.0),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#D8E2ED"),0.22),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#CBD7E5"),1.0)},
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(new GradientStopCollection{
                    new GradientStop((Color)ColorConverter.ConvertFromString("#4D5868"),0.0),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#3B4452"),0.32),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#2E3540"),1.0)},
                    new Point(0,0),new Point(0,1));
            Resources["ActionSurfaceBrush"]=light
                ?new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#FFFFFF"),
                    (Color)ColorConverter.ConvertFromString("#F6F9FC"),
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#303641"),
                    (Color)ColorConverter.ConvertFromString("#282E37"),
                    new Point(0,0),new Point(0,1));
            Resources["ActionBorderBrush"]=light
                ?new LinearGradientBrush(new GradientStopCollection{
                    new GradientStop((Color)ColorConverter.ConvertFromString("#E2E9F2"),0.0),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#D8E2EE"),0.80),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#CBD7E6"),1.0)},
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(new GradientStopCollection{
                    new GradientStop((Color)ColorConverter.ConvertFromString("#475161"),0.0),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#3A4350"),0.30),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#323A46"),1.0)},
                    new Point(0,0),new Point(0,1));
            Resources["SoftBtnSurface"]=Brush(light?"#F2F6FA":"#2A303A");
            Resources["SoftBtnHover"]=Brush(light?"#E7F0F9":"#343D4A");
            Resources["TonalBg"]=Brush(light?"#EEF5FD":"#1E3247");
            Resources["TonalHover"]=Brush(light?"#E1EEFB":"#253F5A");
            Resources["TonalBorder"]=Brush(light?"#D2E3F7":"#2F5275");
            Resources["TonalInk"]=Brush(light?"#2365A8":"#8CD0FC");
            Resources["LaunchTileBg"]=light
                ?new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#F2F7FD"),
                    (Color)ColorConverter.ConvertFromString("#EAF3FC"),
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#1E3348"),
                    (Color)ColorConverter.ConvertFromString("#182A3B"),
                    new Point(0,0),new Point(0,1));
            Resources["LaunchTileHover"]=Brush(light?"#DFEEFB":"#26415C");
            Resources["LaunchTileBorder"]=Brush(light?"#CFE2F7":"#385D82");
            Resources["ModalScrim"]=Brush(light?"#6014202E":"#88060A10");
            Resources["CockpitLogBg"]=Brush(light?"#F6F9FC":"#1A1F26");
            Resources["CockpitActiveRowBg"]=Brush(light?"#F0F6FE":"#1D3145");
            Resources["CockpitStepPendingBg"]=Brush(light?"#ECF1F7":"#2B333E");
            Resources["CockpitRailPending"]=Brush(light?"#D9E3EE":"#384250");
            Resources["SegmentedTrack"]=Brush(light?"#EDF2F8":"#1B2027");
            Resources["SegActiveBg"]=Brush(light?"#FFFFFF":"#2F3946");
            Resources["SegActiveBorder"]=Brush(light?"#182B79C2":"#28FFFFFF");
            Resources["SegShadowOpacity"]=light?0.07:0.24;
            Resources["InputFocusSurface"]=Brush(light?"#FFFFFF":"#232A33");
            Resources["InputBorderBrush"]=Brush(light?"#1A1F2933":"#20FFFFFF");
            Resources["MarkBgBrush"]=light
                ?new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#3B8AD6"),
                    (Color)ColorConverter.ConvertFromString("#2B79C2"),
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#3683CE"),
                    (Color)ColorConverter.ConvertFromString("#286EB5"),
                    new Point(0,0),new Point(0,1));
            Resources["PrimaryBg"]=light
                ?new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#3584CE"),
                    (Color)ColorConverter.ConvertFromString("#2672BA"),
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#2E78C2"),
                    (Color)ColorConverter.ConvertFromString("#2464A6"),
                    new Point(0,0),new Point(0,1));
            Resources["PrimaryBorderBrush"]=light
                ?new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#4A97DC"),
                    (Color)ColorConverter.ConvertFromString("#2164A6"),
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#5BAEF0"),
                    (Color)ColorConverter.ConvertFromString("#215B96"),
                    new Point(0,0),new Point(0,1));
            Resources["PrimaryHoverBg"]=light
                ?new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#2B77BF"),
                    (Color)ColorConverter.ConvertFromString("#1F63A6"),
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#3886D2"),
                    (Color)ColorConverter.ConvertFromString("#2B71B8"),
                    new Point(0,0),new Point(0,1));
            Resources["RailAccent"]=light
                ?new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#4A9CE6"),
                    (Color)ColorConverter.ConvertFromString("#2B79C2"),
                    new Point(0,0),new Point(1,0))
                :new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#85CAFC"),
                    (Color)ColorConverter.ConvertFromString("#4BA3E3"),
                    new Point(0,0),new Point(1,0));
            Resources["TrackSurface"]=light
                ?new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#E1EAF3"),
                    (Color)ColorConverter.ConvertFromString("#ECF2F8"),
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#191E25"),
                    (Color)ColorConverter.ConvertFromString("#212832"),
                    new Point(0,0),new Point(0,1));
            Resources["RailSheen"]=new LinearGradientBrush(new GradientStopCollection{
                new GradientStop((Color)ColorConverter.ConvertFromString(light?"#26FFFFFF":"#20FFFFFF"),0.0),
                new GradientStop((Color)ColorConverter.ConvertFromString("#00FFFFFF"),0.58)},
                new Point(0,0),new Point(0,1));
            Resources["PrimaryTopSheen"]=Brush(light?"#36FFFFFF":"#40A8DBFF");
            Resources["HeroTopGlint"]=new LinearGradientBrush(new GradientStopCollection{
                new GradientStop((Color)ColorConverter.ConvertFromString("#00FFFFFF"),0.0),
                new GradientStop((Color)ColorConverter.ConvertFromString(light?"#CCFFFFFF":"#387CC4FA"),0.28),
                new GradientStop((Color)ColorConverter.ConvertFromString(light?"#88FFFFFF":"#18FFFFFF"),0.72),
                new GradientStop((Color)ColorConverter.ConvertFromString("#00FFFFFF"),1.0)},
                new Point(0,0),new Point(1,0));
            Resources["HeroGlowAccent"]=MakeRadialGlow(light?"#0C2B79C2":"#207CC4FA",light?"#032B79C2":"#087CC4FA");
            Resources["HeroGlowWarn"]=MakeRadialGlow(light?"#14C47618":"#20E8AE52",light?"#05C47618":"#08E8AE52");
            Resources["HeroGlowDanger"]=MakeRadialGlow(light?"#12C42B1C":"#22F28B82",light?"#04C42B1C":"#08F28B82");
            Resources["ChipSurface"]=Brush(light?"#F3F6FA":"#2A313B");
            Resources["ChipBorder"]=Brush(light?"#DFE8F2":"#3C4654");
            Resources["ToggleTrackOff"]=Brush(light?"#D7E1EC":"#353F4C");
            Resources["ToggleBorderOff"]=Brush(light?"#C4D1E0":"#485465");
            Resources["ToggleThumbOff"]=Brush(light?"#FFFFFF":"#C2CBD6");
            Resources["ToggleThumbOn"]=Brush(light?"#FFFFFF":"#0A1D30");
            Resources["CardShadowOpacity"]=light?0.06:0.30;
            Resources["MenuSurface"]=Brush(light?"#FAFCFE":"#232830");
            Resources["RowSurface"]=Brush(light?"#F6F9FC":"#282E38");
            Resources["RowHover"]=Brush(light?"#EDF4FB":"#313946");
            Resources["RowStroke"]=Brush(light?"#E4ECF5":"#37404E");
            Resources["LegendTrackFill"]=Brush(light?"#E3EAF2":"#313A46");
            Resources["LegendTrackStroke"]=Brush(light?"#C7D4E3":"#556274");
        }else{
            Resources["CardSurface"]=light
                ?(Brush)Brush("#FFFFFF")
                :new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#1C2320"),
                    (Color)ColorConverter.ConvertFromString("#151A18"),
                    new Point(0,0),new Point(0,1));
            Resources["HeroCardSurface"]=light
                ?new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#FFFFFF"),
                    (Color)ColorConverter.ConvertFromString("#FCFDFB"),
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(new GradientStopCollection{
                    new GradientStop((Color)ColorConverter.ConvertFromString("#202B27"),0.0),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#18201D"),0.52),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#141917"),1.0)},
                    new Point(0,0),new Point(0,1));
            Resources["CardBorderBrush"]=light
                ?new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#E8EAE5"),
                    (Color)ColorConverter.ConvertFromString("#D6D9D2"),
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(new GradientStopCollection{
                    new GradientStop((Color)ColorConverter.ConvertFromString("#35433D"),0.0),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#26312C"),0.28),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#202825"),1.0)},
                    new Point(0,0),new Point(0,1));
            Resources["HeroCardBorderBrush"]=light
                ?new LinearGradientBrush(new GradientStopCollection{
                    new GradientStop((Color)ColorConverter.ConvertFromString("#ECEEE9"),0.0),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#DFE1DB"),0.82),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#CFD3CA"),1.0)},
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(new GradientStopCollection{
                    new GradientStop((Color)ColorConverter.ConvertFromString("#41534B"),0.0),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#2B3732"),0.24),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#212A26"),1.0)},
                    new Point(0,0),new Point(0,1));
            Resources["WindowBorderBrush"]=light
                ?new LinearGradientBrush(new GradientStopCollection{
                    new GradientStop((Color)ColorConverter.ConvertFromString("#FFFFFF"),0.0),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#D6D9D2"),0.22),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#C7CBC3"),1.0)},
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(new GradientStopCollection{
                    new GradientStop((Color)ColorConverter.ConvertFromString("#4A5C55"),0.0),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#34413C"),0.32),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#26302C"),1.0)},
                    new Point(0,0),new Point(0,1));
            Resources["ActionSurfaceBrush"]=light
                ?new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#FAFBF9"),
                    (Color)ColorConverter.ConvertFromString("#F1F3EE"),
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#252F2B"),
                    (Color)ColorConverter.ConvertFromString("#1D2522"),
                    new Point(0,0),new Point(0,1));
            Resources["ActionBorderBrush"]=light
                ?new LinearGradientBrush(new GradientStopCollection{
                    new GradientStop((Color)ColorConverter.ConvertFromString("#E1E4DD"),0.0),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#D8DBD4"),0.80),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#C6CBC2"),1.0)},
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(new GradientStopCollection{
                    new GradientStop((Color)ColorConverter.ConvertFromString("#3E4D47"),0.0),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#313D38"),0.30),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#28322E"),1.0)},
                    new Point(0,0),new Point(0,1));
            Resources["SoftBtnSurface"]=Brush(light?"#F0F2EE":"#202925");
            Resources["SoftBtnHover"]=Brush(light?"#E4E8E1":"#2A3631");
            Resources["TonalBg"]=Brush(light?"#E7F0EB":"#1A3229");
            Resources["TonalHover"]=Brush(light?"#DAE8E0":"#224236");
            Resources["TonalBorder"]=Brush(light?"#121B4D3E":"#244EB890");
            Resources["TonalInk"]=Brush(light?"#164738":"#77DAB4");
            Resources["LaunchTileBg"]=light
                ?new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#E2F1E9"),
                    (Color)ColorConverter.ConvertFromString("#D4E9DF"),
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#1F3930"),
                    (Color)ColorConverter.ConvertFromString("#172D25"),
                    new Point(0,0),new Point(0,1));
            Resources["LaunchTileHover"]=Brush(light?"#CBE5D8":"#294B3F");
            Resources["LaunchTileBorder"]=Brush(light?"#4A1B4D3E":"#484EB890");
            Resources["ModalScrim"]=Brush(light?"#68111614":"#8C040706");
            Resources["CockpitLogBg"]=Brush(light?"#F4F5F2":"#101513");
            Resources["CockpitActiveRowBg"]=Brush(light?"#EFF5F2":"#1A2B24");
            Resources["CockpitStepPendingBg"]=Brush(light?"#E8ECE7":"#222D28");
            Resources["CockpitRailPending"]=Brush(light?"#D7DDD5":"#2D3A34");
            Resources["SegmentedTrack"]=Brush(light?"#ECEFE9":"#101513");
            Resources["SegActiveBg"]=Brush(light?"#FFFFFF":"#26332D");
            Resources["SegActiveBorder"]=Brush(light?"#12000000":"#28FFFFFF");
            Resources["SegShadowOpacity"]=light?0.09:0.26;
            Resources["InputFocusSurface"]=Brush(light?"#FFFFFF":"#151D1A");
            Resources["InputBorderBrush"]=Brush(light?"#14141715":"#1CFFFFFF");
            Resources["MarkBgBrush"]=light
                ?new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#225E4B"),
                    (Color)ColorConverter.ConvertFromString("#174336"),
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#25644E"),
                    (Color)ColorConverter.ConvertFromString("#194436"),
                    new Point(0,0),new Point(0,1));
            Resources["PrimaryBg"]=light
                ?new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#1F5746"),
                    (Color)ColorConverter.ConvertFromString("#174336"),
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#287159"),
                    (Color)ColorConverter.ConvertFromString("#1D5644"),
                    new Point(0,0),new Point(0,1));
            Resources["PrimaryBorderBrush"]=light
                ?new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#2D735E"),
                    (Color)ColorConverter.ConvertFromString("#143B2F"),
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#55BE9A"),
                    (Color)ColorConverter.ConvertFromString("#2A6D56"),
                    new Point(0,0),new Point(0,1));
            Resources["PrimaryHoverBg"]=light
                ?new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#194B3B"),
                    (Color)ColorConverter.ConvertFromString("#13382C"),
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#2E8065"),
                    (Color)ColorConverter.ConvertFromString("#21614C"),
                    new Point(0,0),new Point(0,1));
            Resources["RailAccent"]=light
                ?new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#246652"),
                    (Color)ColorConverter.ConvertFromString("#194A3B"),
                    new Point(0,0),new Point(1,0))
                :new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#57C69E"),
                    (Color)ColorConverter.ConvertFromString("#3B9D7A"),
                    new Point(0,0),new Point(1,0));
            Resources["TrackSurface"]=light
                ?new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#D8DBD4"),
                    (Color)ColorConverter.ConvertFromString("#E5E7E2"),
                    new Point(0,0),new Point(0,1))
                :new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#0A0E0C"),
                    (Color)ColorConverter.ConvertFromString("#121815"),
                    new Point(0,0),new Point(0,1));
            Resources["RailSheen"]=new LinearGradientBrush(new GradientStopCollection{
                new GradientStop((Color)ColorConverter.ConvertFromString(light?"#26FFFFFF":"#20FFFFFF"),0.0),
                new GradientStop((Color)ColorConverter.ConvertFromString("#00FFFFFF"),0.58)},
                new Point(0,0),new Point(0,1));
            Resources["PrimaryTopSheen"]=Brush(light?"#36FFFFFF":"#44A8F0D6");
            Resources["HeroTopGlint"]=new LinearGradientBrush(new GradientStopCollection{
                new GradientStop((Color)ColorConverter.ConvertFromString("#00FFFFFF"),0.0),
                new GradientStop((Color)ColorConverter.ConvertFromString(light?"#CCFFFFFF":"#428FE2C4"),0.28),
                new GradientStop((Color)ColorConverter.ConvertFromString(light?"#88FFFFFF":"#18FFFFFF"),0.72),
                new GradientStop((Color)ColorConverter.ConvertFromString("#00FFFFFF"),1.0)},
                new Point(0,0),new Point(1,0));
            Resources["HeroGlowAccent"]=MakeRadialGlow(light?"#101B4D3E":"#244EB890",light?"#041B4D3E":"#094EB890");
            Resources["HeroGlowWarn"]=MakeRadialGlow(light?"#14C47618":"#20E8AE52",light?"#05C47618":"#08E8AE52");
            Resources["HeroGlowDanger"]=MakeRadialGlow(light?"#12B83227":"#22EC7A6E",light?"#04B83227":"#08EC7A6E");
            Resources["ChipSurface"]=Brush(light?"#F1F3EE":"#1F2824");
            Resources["ChipBorder"]=Brush(light?"#E0E4DC":"#31403A");
            Resources["ToggleTrackOff"]=Brush(light?"#D7DBD3":"#2A3430");
            Resources["ToggleBorderOff"]=Brush(light?"#C4C9C0":"#3B4A44");
            Resources["ToggleThumbOff"]=Brush(light?"#FFFFFF":"#B2BCB7");
            Resources["ToggleThumbOn"]=Brush(light?"#FFFFFF":"#081A13");
            Resources["CardShadowOpacity"]=light?0.075:0.32;
            Resources["MenuSurface"]=Brush(light?"#F9F9F7":"#181E1C");
            Resources["RowSurface"]=Brush(light?"#F4F4F0":"#212925");
            Resources["RowHover"]=Brush(light?"#EAECE7":"#2A3631");
            Resources["RowStroke"]=Brush(light?"#E3E4DF":"#2A3430");
            Resources["LegendTrackFill"]=Brush(light?"#E1E3DE":"#2A3530");
            Resources["LegendTrackStroke"]=Brush(light?"#C4C8C0":"#55665F");
        }
        var hatchGroup=new DrawingGroup {ClipGeometry=new RectangleGeometry(new Rect(0,0,6,6))};
        hatchGroup.Children.Add(new GeometryDrawing(Brush(light?"#F3D8B4":"#3D2C13"),null,new RectangleGeometry(new Rect(0,0,6,6))));
        var hatchPen=new Pen(Brush(light?"#C47618":"#E4AB4F"),light?1.3:1.15){StartLineCap=PenLineCap.Flat,EndLineCap=PenLineCap.Flat};
        hatchGroup.Children.Add(new GeometryDrawing(null,hatchPen,Geometry.Parse("M -2,8 L 8,-2 M -2,2 L 2,-2 M 4,8 L 8,4")));
        var hatch=new DrawingBrush(hatchGroup){
            TileMode=TileMode.Tile,
            Viewport=new Rect(0,0,6,6),ViewportUnits=BrushMappingMode.Absolute,
            Viewbox=new Rect(0,0,6,6),ViewboxUnits=BrushMappingMode.Absolute,
            Stretch=Stretch.None
        };
        RenderOptions.SetCachingHint(hatch,CachingHint.Cache);
        hatch.Freeze();
        Resources["FrozenHatch"]=hatch;
        if(edgeDock!=null)edgeDock.UpdateAccent(Resource("Accent"));
        UpdateOfficialButtonProminence();
        if(cockpitSession!=null&&root!=null)RenderCockpit();
    }
    private void UpdateOfficialButtonProminence()
    {
        bool isPrimaryHero=root==null||B<Button>("TeamSetupButton").Visibility!=Visibility.Visible;
        if(Brand.CpaOnly){
            Resources["CpaTileBadgeBg"]=Brush(light?"#3B8AD6":"#2E78C2");
            Resources["CpaTileTitleInk"]=Brush(light?"#1B4978":"#E8F4FF");
            Resources["CpaTileSubInk"]=Brush(light?"#53799E":"#9ECAF2");
            Resources["CpaTileArrowBg"]=Brush(light?"#162B79C2":"#267CC4FA");
            Resources["CpaTileArrowInk"]=Brush(light?"#2365A8":"#8CD0FC");
        }
        if(root!=null){
            var btn=B<Button>("OfficialCodexButton");
            if(Brand.CpaOnly)
                btn.Style=(Style)root.Resources[isPrimaryHero?"LaunchTileButton":"ActionButton"];
            else
                btn.Style=(Style)root.Resources[isPrimaryHero?"PrimaryButton":"LaunchTileButton"];
        }
        if(Brand.CpaOnly&&isPrimaryHero){
            Resources["OfficialBadgeBg"]=Brush(light?"#3B8AD6":"#2E78C2");
            Resources["OfficialBadgeInk"]=Brush("#FFFFFF");
            Resources["OfficialTitleInk"]=Brush(light?"#1B4978":"#E8F4FF");
            Resources["OfficialSubInk"]=Brush(light?"#53799E":"#9ECAF2");
            Resources["OfficialArrowBg"]=Brush(light?"#162B79C2":"#267CC4FA");
            Resources["OfficialArrowInk"]=Brush(light?"#2365A8":"#8CD0FC");
        }else if(Brand.CpaOnly){
            Resources["OfficialBadgeBg"]=Brush(light?"#EAF3FC":"#1E3247");
            Resources["OfficialBadgeInk"]=Brush(light?"#2B79C2":"#7CC4FA");
            Resources["OfficialTitleInk"]=Resources["Ink"];
            Resources["OfficialSubInk"]=Resources["Muted"];
            Resources["OfficialArrowBg"]=Brush(light?"#101F2933":"#1AFFFFFF");
            Resources["OfficialArrowInk"]=Resources["Muted"];
        }else if(isPrimaryHero){
            Resources["OfficialBadgeBg"]=Brush(light?"#26FFFFFF":"#24FFFFFF");
            Resources["OfficialBadgeInk"]=Brush(light?"#D8EFAE":"#F4F8F6");
            Resources["OfficialTitleInk"]=Resources["PrimaryInk"];
            Resources["OfficialSubInk"]=Resources["PrimarySubInk"];
            Resources["OfficialArrowBg"]=Brush(light?"#24FFFFFF":"#22FFFFFF");
            Resources["OfficialArrowInk"]=Resources["PrimaryInk"];
        }else{
            Resources["OfficialBadgeBg"]=Resources["Accent"];
            Resources["OfficialBadgeInk"]=Brush(light?"#FFFFFF":"#071711");
            Resources["OfficialTitleInk"]=Brush(light?"#0F3A2C":"#E4F7EE");
            Resources["OfficialSubInk"]=Brush(light?"#356151":"#96C9B5");
            Resources["OfficialArrowBg"]=Brush(light?"#1E1B4D3E":"#284EB890");
            Resources["OfficialArrowInk"]=Brush(light?"#154738":"#7AE0B9");
        }
    }
    private static RadialGradientBrush MakeRadialGlow(string centerHex,string midHex)
    {
        var glow=new RadialGradientBrush(new GradientStopCollection{
            new GradientStop((Color)ColorConverter.ConvertFromString(centerHex),0.0),
            new GradientStop((Color)ColorConverter.ConvertFromString(midHex),0.45),
            new GradientStop(Colors.Transparent,1.0)}) {
                GradientOrigin=new Point(0.14,0.0),Center=new Point(0.14,0.0),RadiusX=0.78,RadiusY=0.82
            };
        glow.Freeze();
        return glow;
    }
    private void UpdateWindowSurface()
    {
        if(Brand.CpaOnly) Resources["WindowSurface"]=Brush(light?"#F6F8FB":"#1E2228");
        else Resources["WindowSurface"]=Brush(light?"#F7F7F5":"#0D100F");
    }
    private bool MotionEnabled {get{return IsVisible&&SystemParameters.ClientAreaAnimation;}}
    private void BeginOpeningTransition()
    {
        if(!SystemParameters.ClientAreaAnimation)return;
        var pages=B<StackPanel>("Pages");
        var offset=(TranslateTransform)pages.RenderTransform;
        var duration=TimeSpan.FromMilliseconds(150);
        var ease=new CubicEase {EasingMode=EasingMode.EaseOut};
        pages.BeginAnimation(OpacityProperty,new DoubleAnimation(0.80,1,duration) {EasingFunction=ease,FillBehavior=FillBehavior.Stop});
        offset.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(-2,0,duration) {EasingFunction=ease,FillBehavior=FillBehavior.Stop});
    }
    private void ClearOpeningTransition()
    {
        var pages=B<StackPanel>("Pages");
        pages.BeginAnimation(OpacityProperty,null);
        ((TranslateTransform)pages.RenderTransform).BeginAnimation(TranslateTransform.YProperty,null);
    }
    internal void DismissPopup(){if(IsVisible)Hide();}
    private void SetHeadingText(string next,bool forward)
    {
        var heading=B<TextBlock>("Heading");
        if(heading.Text==next)return;
        heading.Text=next;
        if(!MotionEnabled)return;
        var slide=heading.RenderTransform as TranslateTransform;
        var ease=new CubicEase {EasingMode=EasingMode.EaseOut};
        var op=new DoubleAnimation(0.25,1.0,TimeSpan.FromMilliseconds(165)) {EasingFunction=ease};
        op.Completed+=delegate {heading.BeginAnimation(OpacityProperty,null);heading.Opacity=1;};
        heading.BeginAnimation(OpacityProperty,op);
        if(slide!=null){
            var yAnim=new DoubleAnimation(forward?4.0:-4.0,0.0,TimeSpan.FromMilliseconds(175)) {EasingFunction=ease};
            yAnim.Completed+=delegate {slide.BeginAnimation(TranslateTransform.YProperty,null);slide.Y=0;};
            slide.BeginAnimation(TranslateTransform.YProperty,yAnim);
        }
    }
    private static ScrollViewer FindInnerScrollable(DependencyObject origin,ScrollViewer outer,int delta)
    {
        for(var cur=origin;cur!=null&&cur!=outer;cur=cur is Visual?VisualTreeHelper.GetParent(cur):LogicalTreeHelper.GetParent(cur)){
            var inner=cur as ScrollViewer;
            if(inner!=null&&inner!=outer&&inner.ScrollableHeight>0){
                if((delta>0&&inner.VerticalOffset>0)||(delta<0&&inner.VerticalOffset<inner.ScrollableHeight))return inner;
            }
        }
        return null;
    }
    private void OnSmoothMouseWheel(object sender,MouseWheelEventArgs e)
    {
        var scroll=B<ScrollViewer>("PageScroll");
        if(FindInnerScrollable(e.OriginalSource as DependencyObject,scroll,e.Delta)!=null)return;
        if(scroll.ScrollableHeight<=0||!SystemParameters.ClientAreaAnimation)return;
        e.Handled=true;
        if(!smoothScrolling)scrollTarget=scroll.VerticalOffset;
        scrollTarget=Math.Max(0,Math.Min(scroll.ScrollableHeight,scrollTarget-e.Delta*0.65));
        if(!smoothScrolling){
            smoothScrolling=true;
            if(smoothScrollClock==null)smoothScrollClock=System.Diagnostics.Stopwatch.StartNew();
            else smoothScrollClock.Restart();
            smoothScrollLastMs=0;
            CompositionTarget.Rendering+=OnSmoothScrollFrame;
        }
    }
    private void OnSmoothScrollFrame(object sender,EventArgs e)
    {
        var scroll=B<ScrollViewer>("PageScroll");
        if(!IsVisible||scroll.ScrollableHeight<=0){StopSmoothScroll();return;}
        double nowMs=smoothScrollClock==null?16.667:smoothScrollClock.Elapsed.TotalMilliseconds;
        double dt=Math.Max(1.0,Math.Min(50.0,nowMs-smoothScrollLastMs));
        smoothScrollLastMs=nowMs;
        double current=scroll.VerticalOffset,diff=scrollTarget-current;
        if(Math.Abs(diff)<0.45){scroll.ScrollToVerticalOffset(scrollTarget);StopSmoothScroll();return;}
        double alpha=1.0-Math.Pow(1.0-0.28,dt/16.667);
        scroll.ScrollToVerticalOffset(current+diff*alpha);
    }
    private void StopSmoothScroll()
    {
        if(!smoothScrolling)return;
        smoothScrolling=false;
        CompositionTarget.Rendering-=OnSmoothScrollFrame;
        if(smoothScrollClock!=null)smoothScrollClock.Stop();
    }
    private void OnExpanderLoaded(object sender,RoutedEventArgs e)
    {
        var exp=e.OriginalSource as Expander;
        if(exp==null)return;
        var chevron=FindVisualChild<TextBlock>(exp,"Chevron");
        var rot=chevron==null?null:chevron.RenderTransform as RotateTransform;
        if(rot!=null){rot.BeginAnimation(RotateTransform.AngleProperty,null);rot.Angle=exp.IsExpanded?180:0;}
    }
    private void AnimatePageIn(FrameworkElement page,bool forward)
    {
        if(page==null)return;
        var slide=page.RenderTransform as TranslateTransform;
        if(slide==null){slide=new TranslateTransform();page.RenderTransform=slide;}
        if(!MotionEnabled){
            page.BeginAnimation(OpacityProperty,null);page.Opacity=1;
            slide.BeginAnimation(TranslateTransform.XProperty,null);slide.X=0;
            return;
        }
        var ease=new ExponentialEase {Exponent=5,EasingMode=EasingMode.EaseOut};
        var fade=new DoubleAnimation(0.0,1.0,TimeSpan.FromMilliseconds(175)) {EasingFunction=new CubicEase {EasingMode=EasingMode.EaseOut}};
        fade.Completed+=delegate {page.BeginAnimation(OpacityProperty,null);page.Opacity=1;};
        page.BeginAnimation(OpacityProperty,fade);
        var xAnim=new DoubleAnimation(forward?14.0:-12.0,0.0,TimeSpan.FromMilliseconds(225)) {EasingFunction=ease};
        xAnim.Completed+=delegate {slide.BeginAnimation(TranslateTransform.XProperty,null);slide.X=0;};
        slide.BeginAnimation(TranslateTransform.XProperty,xAnim);
    }
    private static T FindVisualChild<T>(DependencyObject parent,string name) where T:FrameworkElement
    {
        if(parent==null)return null;
        int count=VisualTreeHelper.GetChildrenCount(parent);
        for(int i=0;i<count;i++){
            var child=VisualTreeHelper.GetChild(parent,i);
            var fe=child as T;
            if(fe!=null&&fe.Name==name)return fe;
            var nested=FindVisualChild<T>(child,name);
            if(nested!=null)return nested;
        }
        return null;
    }
    private void OnExpanderExpanded(object sender,RoutedEventArgs e)
    {
        var exp=e.OriginalSource as Expander;
        if(exp==null)return;
        var chevron=FindVisualChild<TextBlock>(exp,"Chevron");
        var rot=chevron==null?null:chevron.RenderTransform as RotateTransform;
        var clip=FindVisualChild<Border>(exp,"ExpandedClip");
        var content=FindVisualChild<ContentPresenter>(exp,"ExpandedContent");
        var slide=content==null?null:content.RenderTransform as TranslateTransform;
        if(!MotionEnabled){
            if(rot!=null){rot.BeginAnimation(RotateTransform.AngleProperty,null);rot.Angle=180;}
            if(clip!=null){clip.BeginAnimation(HeightProperty,null);clip.Height=double.NaN;}
            if(content!=null){content.BeginAnimation(OpacityProperty,null);content.Opacity=1;}
            if(slide!=null){slide.BeginAnimation(TranslateTransform.YProperty,null);slide.Y=0;}
            return;
        }
        var ease=new ExponentialEase {Exponent=4,EasingMode=EasingMode.EaseOut};
        if(rot!=null){
            var rAnim=new DoubleAnimation(0.0,180.0,TimeSpan.FromMilliseconds(190)) {EasingFunction=ease};
            rAnim.Completed+=delegate {rot.BeginAnimation(RotateTransform.AngleProperty,null);rot.Angle=180;};
            rot.BeginAnimation(RotateTransform.AngleProperty,rAnim);
        }
        if(clip!=null&&content!=null){
            content.Measure(new Size(Math.Max(100,exp.ActualWidth),1600));
            double targetH=content.DesiredSize.Height;
            if(targetH>1){
                var hAnim=new DoubleAnimation(0.0,targetH,TimeSpan.FromMilliseconds(210)) {EasingFunction=ease};
                hAnim.Completed+=delegate {clip.BeginAnimation(HeightProperty,null);clip.Height=double.NaN;};
                clip.BeginAnimation(HeightProperty,hAnim);
            }
        }
        if(content!=null){
            var oAnim=new DoubleAnimation(0.0,1.0,TimeSpan.FromMilliseconds(175)) {EasingFunction=new CubicEase {EasingMode=EasingMode.EaseOut}};
            oAnim.Completed+=delegate {content.BeginAnimation(OpacityProperty,null);content.Opacity=1;};
            content.BeginAnimation(OpacityProperty,oAnim);
        }
        if(slide!=null){
            var yAnim=new DoubleAnimation(-6.0,0.0,TimeSpan.FromMilliseconds(200)) {EasingFunction=ease};
            yAnim.Completed+=delegate {slide.BeginAnimation(TranslateTransform.YProperty,null);slide.Y=0;};
            slide.BeginAnimation(TranslateTransform.YProperty,yAnim);
        }
    }
    private void OnExpanderCollapsed(object sender,RoutedEventArgs e)
    {
        var exp=e.OriginalSource as Expander;
        if(exp==null)return;
        var clip=FindVisualChild<Border>(exp,"ExpandedClip");
        if(clip!=null){clip.BeginAnimation(HeightProperty,null);clip.Height=double.NaN;}
        var chevron=FindVisualChild<TextBlock>(exp,"Chevron");
        var rot=chevron==null?null:chevron.RenderTransform as RotateTransform;
        if(rot==null)return;
        if(!MotionEnabled){rot.BeginAnimation(RotateTransform.AngleProperty,null);rot.Angle=0;return;}
        var rAnim=new DoubleAnimation(180.0,0.0,TimeSpan.FromMilliseconds(180)) {EasingFunction=new ExponentialEase {Exponent=4,EasingMode=EasingMode.EaseOut}};
        rAnim.Completed+=delegate {rot.BeginAnimation(RotateTransform.AngleProperty,null);rot.Angle=0;};
        rot.BeginAnimation(RotateTransform.AngleProperty,rAnim);
    }
    private void AnimateToggleSwitch(CheckBox cb,bool checkedState)
    {
        var thumb=FindVisualChild<Border>(cb,"SwitchThumb");
        var fill=FindVisualChild<Border>(cb,"CheckedTrackFill");
        var group=thumb==null?null:thumb.RenderTransform as TransformGroup;
        var slide=group!=null&&group.Children.Count>1?group.Children[1] as TranslateTransform:null;
        if(!MotionEnabled){
            if(slide!=null){slide.BeginAnimation(TranslateTransform.XProperty,null);slide.X=0;}
            if(fill!=null){fill.BeginAnimation(OpacityProperty,null);fill.Opacity=checkedState?1:0;}
            return;
        }
        if(fill!=null){
            var fAnim=new DoubleAnimation(checkedState?0.0:1.0,checkedState?1.0:0.0,TimeSpan.FromMilliseconds(175)) {EasingFunction=new CubicEase {EasingMode=EasingMode.EaseOut}};
            fAnim.Completed+=delegate {fill.BeginAnimation(OpacityProperty,null);fill.Opacity=checkedState?1:0;};
            fill.BeginAnimation(OpacityProperty,fAnim);
        }
        if(slide!=null){
            var anim=new DoubleAnimation(checkedState?-16.0:16.0,0.0,TimeSpan.FromMilliseconds(210)) {EasingFunction=new BackEase {EasingMode=EasingMode.EaseOut,Amplitude=0.18}};
            anim.Completed+=delegate {slide.BeginAnimation(TranslateTransform.XProperty,null);slide.X=0;};
            slide.BeginAnimation(TranslateTransform.XProperty,anim);
        }
    }
    private void OnCheckBoxChecked(object sender,RoutedEventArgs e)
    {
        var cb=e.OriginalSource as CheckBox;
        if(cb==null)return;
        if(object.Equals(cb.Tag,"Switch")){AnimateToggleSwitch(cb,true);return;}
        if(!MotionEnabled)return;
        var glyph=FindVisualChild<TextBlock>(cb,"CheckGlyph");
        var scale=glyph==null?null:glyph.RenderTransform as ScaleTransform;
        if(scale==null)return;
        var ease=new BackEase {EasingMode=EasingMode.EaseOut,Amplitude=0.35};
        var sx=new DoubleAnimation(0.55,1.0,TimeSpan.FromMilliseconds(170)) {EasingFunction=ease};
        var sy=new DoubleAnimation(0.55,1.0,TimeSpan.FromMilliseconds(170)) {EasingFunction=ease};
        sx.Completed+=delegate {scale.BeginAnimation(ScaleTransform.ScaleXProperty,null);scale.ScaleX=1;};
        sy.Completed+=delegate {scale.BeginAnimation(ScaleTransform.ScaleYProperty,null);scale.ScaleY=1;};
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,sx);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,sy);
    }
    private void OnCheckBoxUnchecked(object sender,RoutedEventArgs e)
    {
        var cb=e.OriginalSource as CheckBox;
        if(cb!=null&&object.Equals(cb.Tag,"Switch"))AnimateToggleSwitch(cb,false);
    }
    private static double RoundHalf(double value,double min,double max)
    {
        double clamped=Math.Max(min,Math.Min(max,value));
        return Math.Round(clamped*2.0,MidpointRounding.AwayFromZero)/2.0;
    }
    private static double RoundInt(double value,double min,double max)
    {
        return Math.Round(Math.Max(min,Math.Min(max,value)),MidpointRounding.AwayFromZero);
    }
    private static double InitialDpiScale()
    {
        IntPtr bar=DesktopFacts.FindWindow("Shell_TrayWnd",null);
        uint dpi=bar==IntPtr.Zero?0:DesktopFacts.GetDpiForWindow(bar);
        return dpi>=96?dpi/96.0:1.0;
    }
    private void SyncAdaptiveScaleFromScreen()
    {
        if(viewportOverride)return;
        var handle=new WindowInteropHelper(this).Handle;
        var screen=userPositioned&&handle!=IntPtr.Zero
            ?System.Windows.Forms.Screen.FromHandle(handle)
            :System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
        double dpiScale=InitialDpiScale();
        var source=handle==IntPtr.Zero?null:HwndSource.FromHwnd(handle);
        if(source!=null&&source.CompositionTarget!=null&&source.CompositionTarget.TransformToDevice.M11>0)
            dpiScale=source.CompositionTarget.TransformToDevice.M11;
        else if(handle!=IntPtr.Zero) {
            uint winDpi=DesktopFacts.GetDpiForWindow(handle);
            if(winDpi>=96)dpiScale=winDpi/96.0;
        }
        var area=screen.WorkingArea;
        ApplyAdaptiveScale(area.Width/dpiScale,area.Height/dpiScale,dpiScale);
    }
    internal void ApplyViewportScale(double workWidthDip,double workHeightDip,double dpiScale)
    {
        viewportOverride=workWidthDip>0&&workHeightDip>0&&dpiScale>0;
        if(viewportOverride)ApplyAdaptiveScale(workWidthDip,workHeightDip,dpiScale);
        else SyncAdaptiveScaleFromScreen();
    }
    internal double CurrentScaleFactor {get{return scaleFactor;}}
    internal double CurrentDockGap {get{return dockGap;}}
    private void ApplyAdaptiveScale(double workWidthDip,double workHeightDip,double dpiScale)
    {
        if(workWidthDip<=0)workWidthDip=1920;
        if(workHeightDip<=0)workHeightDip=1032;
        if(dpiScale<=0)dpiScale=1.0;
        if(Math.Abs(workWidthDip-lastWorkW)<1.0&&Math.Abs(workHeightDip-lastWorkH)<1.0&&Math.Abs(dpiScale-lastDpiScale)<0.01&&Resources.Contains("FontBody"))
            return;
        lastWorkW=workWidthDip;lastWorkH=workHeightDip;lastDpiScale=dpiScale;

        double widthFactor=workWidthDip/1920.0;
        double heightFactor=workHeightDip/1032.0;
        double viewport=Math.Min(widthFactor,heightFactor);
        double k=viewport<1.0
            ?1.0-(1.0-viewport)*0.34
            :1.0+(viewport-1.0)*0.15;
        if(dpiScale>1.0)k-=Math.Min(0.035,(dpiScale-1.0)*0.035);
        k=Math.Max(0.86,Math.Min(1.06,k));
        scaleFactor=k;

        double t=(k-0.86)/0.20;
        double maxByScreen=Math.Max(304.0,Math.Floor(workWidthDip*0.275));
        double targetWidth=Math.Min(maxByScreen,Math.Round(316.0+t*42.0));
        if(Math.Abs(Width-targetWidth)>=0.5){Width=targetWidth;desiredHeight=double.NaN;}

        double bodyFloor=dpiScale>=1.45?11.5:12.0;
        double captionFloor=dpiScale>=1.45?10.5:(dpiScale<=1.05?12.0:11.0);
        double fontBody=RoundHalf(12.5*k,bodyFloor,13.5);
        double fontNote=RoundHalf(12.0*k,Math.Max(captionFloor,bodyFloor-0.5),13.0);
        double fontCaption=RoundHalf(11.5*k,captionFloor,12.0);

        Resources["FontHero"]=RoundHalf(28.0*k,24.0,30.0);
        Resources["FontPersonalPct"]=RoundHalf(24.0*k,21.0,26.0);
        Resources["FontCpaPct"]=RoundHalf(21.0*k,18.5,22.5);
        Resources["FontMetric"]=RoundHalf(15.0*k,13.5,16.0);
        Resources["FontAccount"]=RoundHalf(14.5*k,13.0,15.5);
        Resources["FontHeading"]=RoundHalf(14.0*k,12.5,15.0);
        Resources["FontSection"]=RoundHalf(13.5*k,12.5,14.0);
        Resources["FontLedgerTotal"]=RoundHalf(13.0*k,bodyFloor+0.5,14.0);
        Resources["FontBody"]=fontBody;
        Resources["FontNote"]=fontNote;
        Resources["FontCaption"]=fontCaption;
        Resources["FontPrimarySub"]=RoundHalf(11.0*k,captionFloor,12.0);
        Resources["FontHeaderIcon"]=RoundHalf(12.5*k,11.0,13.5);
        Resources["FontCloseIcon"]=RoundHalf(11.5*k,10.0,12.5);
        Resources["FontMicro"]=RoundHalf(10.5*k,9.5,11.0);

        Resources["LineHeightBody"]=RoundHalf(fontBody*1.48,fontBody+4.5,20.5);
        Resources["LineHeightNote"]=RoundHalf(fontNote*1.48,fontNote+4.5,19.5);
        Resources["LineHeightCaption"]=RoundHalf(fontCaption*1.45,fontCaption+4.0,18.0);

        double checkSize=RoundInt(16.0*k,14.0,18.0);
        Resources["HeaderBtnSize"]=RoundInt(28.0*k,25.0,30.0);
        Resources["MarkSize"]=RoundInt(20.0*k,18.0,22.0);
        Resources["MarkGlyphW"]=RoundHalf(12.0*k,10.5,13.0);
        Resources["MarkGlyphH"]=RoundHalf(10.0*k,8.5,11.0);
        Resources["ControlMinHeight"]=RoundInt(32.0*k,28.0,34.0);
        Resources["SmallButtonHeight"]=RoundInt(30.0*k,26.0,32.0);
        Resources["PrimaryCtaHeight"]=RoundInt(43.0*k,38.0,46.0);
        Resources["OfficialCtaHeight"]=RoundInt(33.0*k,29.0,36.0);
        Resources["ButtonMinWidth"]=RoundInt(74.0*k,66.0,82.0);
        Resources["PrimarySaveMinWidth"]=RoundInt(84.0*k,76.0,94.0);
        Resources["CheckBoxSize"]=checkSize;
        Resources["RailHeight"]=RoundInt(9.0*k,8.0,10.0);
        Resources["CpaBarHeight"]=RoundInt(5.0*k,4.0,6.0);
        Resources["LegendSwatchSize"]=RoundInt(8.0*k,7.0,9.0);
        Resources["RowMinTextHeight"]=RoundInt(16.0*k,14.0,18.0);

        double outX=RoundInt(13.0*k,10.0,15.0),outTop=RoundInt(10.0*k,8.0,12.0),outBot=RoundInt(11.0*k,9.0,13.0);
        double cardX=RoundInt(12.0*k,10.0,14.0),cardY=RoundInt(10.0*k,8.0,12.0);
        double compactY=RoundInt(4.0*k,3.0,5.0);
        double btnX=RoundInt(11.0*k,8.0,12.0),btnY=RoundInt(5.0*k,4.0,6.0);
        double inpX=RoundInt(9.0*k,7.0,10.0),inpY=RoundInt(5.0*k,4.0,6.0);
        double alertX=RoundInt(9.0*k,8.0,10.0),alertY=RoundInt(6.0*k,5.0,8.0);

        double shellX=Math.Max(4.0,outX-6.0);
        Resources["OuterPadding"]=new Thickness(shellX,outTop,shellX,outBot);
        Resources["CardPadding"]=new Thickness(cardX,cardY,cardX,cardY);
        Resources["HeroCardPadding"]=new Thickness(cardX,cardY,cardX,Math.Max(7.0,cardY-1.0));
        Resources["CompactCardPadding"]=new Thickness(cardX,compactY,cardX,compactY);
        Resources["HeaderMargin"]=new Thickness(6,0,6,RoundInt(8.0*k,6.0,10.0));
        Resources["CardGapMargin"]=new Thickness(0,0,0,RoundInt(8.0*k,6.0,9.0));
        Resources["SectionTitleMargin"]=new Thickness(0,0,0,RoundInt(7.0*k,5.0,9.0));
        Resources["FieldGapMargin"]=new Thickness(0,0,0,RoundInt(10.0*k,8.0,12.0));
        Resources["ButtonPadding"]=new Thickness(btnX,btnY,btnX,btnY);
        Resources["LaunchTilePadding"]=new Thickness(Math.Max(10.0,btnX+1.0),Math.Max(6.0,btnY+1.5),Math.Max(10.0,btnX+1.0),Math.Max(6.0,btnY+1.5));
        Resources["RefreshButtonPadding"]=new Thickness(Math.Max(8.0,btnX-1.0),Math.Max(4.0,btnY-0.5),Math.Max(8.0,btnX-1.0),Math.Max(4.0,btnY-0.5));
        Resources["InputPadding"]=new Thickness(inpX,inpY,inpX,inpY);
        Resources["ComboPadding"]=new Thickness(Math.Max(8.0,inpX+1.0),inpY,Math.Max(8.0,inpX+1.0),inpY);
        Resources["ExpanderHeaderPadding"]=new Thickness(2,RoundInt(5.0*k,4.0,6.0),2,RoundInt(5.0*k,4.0,6.0));
        Resources["AlertPadding"]=new Thickness(alertX,alertY,alertX+1.0,alertY);
        Resources["CheckBoxMargin"]=new Thickness(0,RoundInt(9.0*k,7.0,11.0),0,0);
        Resources["CheckBoxHintMargin"]=new Thickness(checkSize+8.0,3,0,0);
        Resources["LedgerRowMargin"]=new Thickness(0,0,10,RoundInt(3.5*k,3.0,4.5));
        Resources["FooterTopMargin"]=new Thickness(2,RoundInt(7.0*k,6.0,8.0),0,0);
        Resources["AlertTopMargin"]=new Thickness(0,RoundInt(7.0*k,6.0,8.0),0,0);
        Resources["DividerMargin"]=new Thickness(0,RoundInt(6.0*k,5.0,7.0),0,0);

        metricsGap=RoundInt(12.0*k,10.0,14.0);
        Resources["CpaMetricsMargin"]=new Thickness(0,metricsGap,0,0);
        dockGap=RoundInt(8.0*k,6.0,9.0);
        if(root!=null&&data!=null)Render();
    }
    private void DisplayChanged(object sender,EventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(delegate {
            if(closing||viewportOverride)return;
            SyncAdaptiveScaleFromScreen();
            if(IsVisible){MeasurePopup();PositionPopup();}
        }));
    }
    private void ThemeChanged(object sender,Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(delegate {
            if(closing)return;
            bool next=ReadLightTheme();
            if(next==light)return;
            ApplyPalette(next);
            if(new WindowInteropHelper(this).Handle!=IntPtr.Zero)ApplyMaterial(false);
            var status=B<TextBlock>("CodexStatus");
            SetCodexStatus(status.Text,codexStatusError);
            Render();
        }));
    }
    private bool CanDragFrom(DependencyObject source)
    {
        for(var item=source;item!=null&&item!=this;item=item is Visual?VisualTreeHelper.GetParent(item):LogicalTreeHelper.GetParent(item)){
            if(item is System.Windows.Controls.Primitives.ButtonBase||item is System.Windows.Controls.Primitives.TextBoxBase||item is PasswordBox||item is ComboBox||item is ComboBoxItem||item is ListBox||item is ListBoxItem||item is Expander||item is System.Windows.Controls.Primitives.ScrollBar||item is System.Windows.Controls.Primitives.Thumb)return false;
        }
        return source!=null;
    }
    private static SolidColorBrush Brush(string value){var b=(SolidColorBrush)new BrushConverter().ConvertFromInvariantString(value);if(b!=null&&b.CanFreeze)b.Freeze();return b;}
    private Brush Resource(string name){return (Brush)Resources[name];}
    private QuotaAccount MainAccount {get{return data==null?null:data.accounts.FirstOrDefault(a=>a.alias==selected)??data.accounts.FirstOrDefault();}}
    private Brush QuotaBrush(QuotaAccount a,QuotaWindow w)
    {
        if(!AccountPresentation.ColorQuota(a))return Resource("Muted");
        var c=TaskbarStrip.QuotaColor(w==null?null:w.remainingPercent,light);
        var b=new SolidColorBrush(Color.FromRgb(c.R,c.G,c.B));
        b.Freeze();
        return b;
    }
    private void ApplyMaterial(bool initialize=true)
    {
        var handle=new WindowInteropHelper(this).Handle;
        var source=HwndSource.FromHwnd(handle);
        if(source==null)return;
        if(initialize)source.AddHook(KeepResizeAnchor);
        source.CompositionTarget.BackgroundColor=((SolidColorBrush)Resource("WindowSurface")).Color;
        int dark=light?0:1,corner=2,backdrop=1;
        DwmSetWindowAttribute(handle,20,ref dark,4);DwmSetWindowAttribute(handle,33,ref corner,4);
        DwmSetWindowAttribute(handle,38,ref backdrop,4);
    }
    private IntPtr KeepResizeAnchor(IntPtr window,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if(message==0x02E0&&!viewportOverride){ // WM_DPICHANGED
            int newDpi=(int)(wParam.ToInt64()&0xFFFF);
            if(newDpi>=96){
                double nextScale=newDpi/96.0;
                VisualTreeHelper.SetRootDpi(this,new DpiScale(nextScale,nextScale));
                var area=System.Windows.Forms.Screen.FromHandle(window).WorkingArea;
                ApplyAdaptiveScale(area.Width/nextScale,area.Height/nextScale,nextScale);
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate {if(!closing&&IsVisible){MeasurePopup();PositionPopup();}}));
            }
        }
        // Only an interactive move changes placement mode; programmatic layout does not.
        if(message==0x231){userPositioned=true;resizeLift=0;edgeDock.BeginMove();} // WM_ENTERSIZEMOVE
        if(message==0x232)edgeDock.EndMove(); // WM_EXITSIZEMOVE
        if(message==0x46&&edgeDock.Docked&&!resizing){
            var position=(WindowPosition)Marshal.PtrToStructure(lParam,typeof(WindowPosition));WindowRect current;
            if((position.flags&1)==0&&GetWindowRect(window,out current)){
                if((position.flags&2)!=0){position.x=current.left;position.y=current.top;}
                int anchor=position.y+resizeLift;
                int top=edgeDock.ClampTop(anchor,position.height);
                resizeLift=anchor-top;
                if(top!=position.y){position.y=top;position.flags&=~2u;Marshal.StructureToPtr(position,lParam,false);}
            }
        }
        // Keep every resize frame on-screen, including manually placed and pinned popups.
        if(message==0x46&&resizing){
            var position=(WindowPosition)Marshal.PtrToStructure(lParam,typeof(WindowPosition));
            WindowRect current;
            if((position.flags&1)==0&&GetWindowRect(window,out current)){
                bool bottomAnchored=!Topmost&&!userPositioned;
                position.x=current.left;position.y=bottomAnchored?resizeBottom-position.height:resizeTop;position.flags&=~2u;
                var work=System.Windows.Forms.Screen.FromHandle(window).WorkingArea;
                int margin=(int)Math.Ceiling(dockGap/HwndSource.FromHwnd(window).CompositionTarget.TransformFromDevice.M22);
                int proposed=(position.flags&2)!=0?current.top:position.y;
                int top=edgeDock.Docked?edgeDock.ClampTop(proposed,position.height):
                    Math.Max(work.Top+margin,Math.Min(proposed,work.Bottom-position.height-margin));
                resizeLift=bottomAnchored?0:resizeTop-top;
                if(top!=proposed){if((position.flags&2)!=0)position.x=current.left;position.y=top;position.flags&=~2u;}
                if(edgeDock.Docked)edgeDock.ClearStaleTabBounds();
                Marshal.StructureToPtr(position,lParam,false);
            }
        }
        return IntPtr.Zero;
    }
    internal void ShowPopup()
    {
        edgeDock.PrepareShow();
        if(!IsVisible){
            var handle=new WindowInteropHelper(this).EnsureHandle();
            var scale=HwndSource.FromHwnd(handle).CompositionTarget.TransformToDevice;
            VisualTreeHelper.SetRootDpi(this,new DpiScale(scale.M11,scale.M22));
            if(codexActions==null)Settings(false);
            PositionPopup();
            MeasurePopup();
            // Realize the templates while hidden so their rounded sizes settle before the first frame.
            var size=new Size(Width,Height);
            root.Measure(size);
            root.Arrange(new Rect(size));
            MeasurePopup();
            PositionPopup(false);
            openingHeight=desiredHeight;
            BeginOpeningTransition();
            Show();
        }
        edgeDock.Shown();if(ShowActivated){var fh=new WindowInteropHelper(this).Handle;if(fh!=IntPtr.Zero)DesktopFacts.SetForegroundWindow(fh);Activate();}WriteEvidence();
    }
    internal void TogglePopup()
    {
        if(IsVisible&&B<StackPanel>("HomePage").Visibility==Visibility.Visible){DismissPopup();return;}
        if(!IsVisible&&unchecked(Environment.TickCount-lastAutoDismissTick)<240)return;
        ShowPopup();
    }
    private void NavigateBack()
    {
        if(confirmOpen){CloseSwitchConfirm();return;}
        if(codexActions!=null){if(!codexActions.IsBusy)codexActions.Back();return;}
        if(B<StackPanel>("SwitchCockpitPage").Visibility==Visibility.Visible){Settings(true);return;}
        if(editingKey&&connectionStep!=ConnectionStep.Address) {
            ClearKeyDraft();
            ShowConnectionStep(ConnectionStep.Address);
        }
        else if(editingKey)Settings(true);
        else if(B<StackPanel>("SettingsPage").Visibility==Visibility.Visible||B<StackPanel>("HistoryPage").Visibility==Visibility.Visible)Settings(false);
        else DismissPopup();
    }
    private void PositionPopup(bool updateScale=true)
    {
        var handle=new WindowInteropHelper(this).Handle;
        var cursor=System.Windows.Forms.Cursor.Position;
        var screen=userPositioned&&handle!=IntPtr.Zero
            ?System.Windows.Forms.Screen.FromHandle(handle)
            :System.Windows.Forms.Screen.FromPoint(cursor);
        var area=screen.WorkingArea;
        double fromDevice=userPositioned&&handle!=IntPtr.Zero
            ?DesktopFacts.WindowScale(handle)
            :DesktopFacts.MonitorScale(new System.Drawing.Point(area.Left+area.Width/2,area.Top+area.Height/2));
        if(fromDevice<=0)fromDevice=1.0;
        double workW=area.Width*fromDevice,workH=area.Height*fromDevice;
        double dpiScale=1.0/fromDevice;
        if(updateScale&&!viewportOverride)ApplyAdaptiveScale(workW,workH,dpiScale);
        double gap=dockGap;
        MaxHeight=Math.Min(Math.Max(260,workH-gap*2),Math.Min(540,Math.Max(380,Math.Floor(workH*0.56))));
        B<ScrollViewer>("OtherScroll").MaxHeight=Math.Max(84,Math.Min(168,MaxHeight-230));
        int pxGap=(int)Math.Ceiling(gap/fromDevice);
        int pxW=(int)Math.Round(Width/fromDevice);
        int pxH=(int)Math.Round(Math.Min(Height,MaxHeight)/fromDevice);
        int leftPx=area.Left+pxGap,topPx=area.Top+pxGap;
        int rightPx=Math.Max(leftPx,area.Right-pxW-pxGap),bottomPx=Math.Max(topPx,area.Bottom-pxH-pxGap);
        WindowRect current;
        if(userPositioned&&handle!=IntPtr.Zero&&GetWindowRect(handle,out current)) {
            int nx=Math.Max(leftPx,Math.Min(current.left,rightPx));
            int requestedTopPx=current.top+resizeLift;
            int ny=Math.Max(topPx,Math.Min(requestedTopPx,bottomPx));
            resizeLift=requestedTopPx-ny;
            DesktopFacts.SetWindowPos(handle,IntPtr.Zero,nx,ny,0,0,0x15);
        } else if(handle!=IntPtr.Zero) {
            resizeLift=0;
            DesktopFacts.SetWindowPos(handle,IntPtr.Zero,rightPx,bottomPx,0,0,0x15);
        } else {
            double left=area.Left*fromDevice+gap,top=area.Top*fromDevice+gap;
            double right=Math.Max(left,area.Right*fromDevice-Width-gap),bottom=Math.Max(top,area.Bottom*fromDevice-Math.Min(Height,MaxHeight)-gap);
            Left=right;Top=bottom;resizeLift=0;
        }
    }
    private int resizeVersion;
    private void MeasurePopup()
    {
        var header=B<DockPanel>("PopupHeader");
        header.Measure(new Size(Width,double.PositiveInfinity));
        var footer=B<Border>("CockpitDockedFooter");
        double footerH=0;
        if(footer.Visibility==Visibility.Visible){
            footer.Measure(new Size(Width,double.PositiveInfinity));
            footerH=footer.DesiredSize.Height;
        }
        // The ScrollViewer extent is stale while the popup is hidden or changing pages.
        var pages=B<StackPanel>("Pages");
        double innerWidth=Math.Max(1,Width-root.Padding.Left-root.Padding.Right-root.BorderThickness.Left-root.BorderThickness.Right);
        pages.Measure(new Size(innerWidth,double.PositiveInfinity));
        double raw=root.Padding.Top+root.Padding.Bottom+root.BorderThickness.Top+root.BorderThickness.Bottom+
            header.DesiredSize.Height+footerH+pages.DesiredSize.Height;
        ResizePopup(Math.Ceiling(raw)+1.0);
    }
    private void ResizePopup(double contentHeight)
    {
        double target=Math.Min(MaxHeight,contentHeight);
        if(Math.Abs(target-desiredHeight)<0.5)return;
        // DPI rounding can change the measured size over several initial layout passes.
        // Keep the opening frame steady until content changes enough to warrant resizing.
        if(IsVisible&&!double.IsNaN(openingHeight)){
            if(Math.Abs(openingHeight-target)<=6)return;
            openingHeight=double.NaN;
        }
        desiredHeight=target;double current=ActualHeight;
        if(IsVisible&&current>0){
            WindowRect bounds;GetWindowRect(new WindowInteropHelper(this).Handle,out bounds);resizeBottom=bounds.bottom;resizeTop=bounds.top+resizeLift;resizing=true;
            int version=++resizeVersion;
            var animation=new DoubleAnimation(current,target,TimeSpan.FromMilliseconds(220)) {EasingFunction=new ExponentialEase {Exponent=4,EasingMode=EasingMode.EaseOut}};
            animation.Completed+=delegate {if(closing||version!=resizeVersion)return;Height=desiredHeight;BeginAnimation(HeightProperty,null);resizing=false;};
            BeginAnimation(HeightProperty,animation);
        }else {resizeVersion++;Height=target;BeginAnimation(HeightProperty,null);resizing=false;}
    }
    internal void SetData(QuotaResult next){data=next;B<TextBlock>("FailureText").Text="";B<TextBlock>("FailureText").Visibility=Visibility.Hidden;Render();}
    internal void SetAccounts(QuotaResult next,string alias){selected=alias;SetData(next);}
    internal void SetPrimary(string alias){if(selected==alias)return;selected=alias;Render();}
    internal void ClearData(){data=null;selected=null;noteAlias=null;expanded.Clear();otherAccountsAutoExpanded=false;B<TextBlock>("FailureText").Text="";B<TextBlock>("FailureText").Visibility=Visibility.Hidden;B<Expander>("OtherAccounts").IsExpanded=false;Render();}
    internal void SetPinned(bool value){Topmost=value||edgeDock.Docked;B<CheckBox>("PinSetting").IsChecked=value;}
    internal void SetStartup(bool value){B<CheckBox>("StartupSetting").IsChecked=value;}
    internal void SetPaused(bool value){paused=value;Render();}
    internal void SetMode(int value){if(value>=0&&value<5){suppressingComboSync=true;try{B<ComboBox>("DisplayMode").SelectedIndex=value;}finally{suppressingComboSync=false;}}}
    internal void SetTaskbarStatus(string value){B<TextBlock>("TaskbarStatus").Text=value??"";}
    internal void SetKeyLabel(string value){B<TextBlock>("KeyLabel").Text=string.IsNullOrEmpty(value)?"尚未配置密钥":"密钥已配置 · ··"+value.Substring(Math.Max(0,value.Length-2));B<TextBlock>("ServerAddress").Text=string.IsNullOrEmpty(QuotaApi.BaseUrl)?"尚未配置":QuotaApi.BaseUrl;}
    private string sub2Server;
    private bool sub2Mode {get{return Brand.MemberOnly||sub2Server!=null;}}
    internal void SetSource(string origin, bool signedIn, string key)
    {
        sub2Server=origin;
        sourceConnected=sub2Mode?signedIn:!string.IsNullOrEmpty(key);
        if (sub2Mode) {
            B<TextBlock>("KeyLabel").Text = signedIn?"成员已登录":"成员尚未登录";
            B<TextBlock>("ServerAddress").Text = sub2Server;
        } else SetKeyLabel(key);
        B<CheckBox>("UseSystemProxySetting").IsChecked=ServiceEndpoint.UseSystemProxy;
        B<StackPanel>("AccountNoteSettings").Visibility = sub2Mode?Visibility.Collapsed:Visibility.Visible;
        B<Button>("TeamSetupButton").Visibility = sourceConnected?Visibility.Visible:Visibility.Collapsed;
        B<TextBlock>("TeamSetupTitle").Text = sub2Mode?"打开团队 Codex":"打开 CPA Codex";
        B<TextBlock>("TeamSetupSub").Text = sub2Mode?"使用团队周期额度":"使用 CPA 密钥一键配置";
        AutomationProperties.SetName(B<Button>("TeamSetupButton"), sub2Mode?"打开团队 Codex":"打开 CPA Codex");
        B<Button>("TeamSetupButton").ToolTip = sub2Mode?"继续本机聊天时，上下文会发给团队网关。":"动态拉取模型并写入 CPA 配置，随时可切回官方 Codex。";
        B<ComboBoxItem>("DefaultCodexProxyItem").Content = sub2Mode?"团队 Switchbox":"CPA 代理";
        SetDefaultCodex(B<ComboBox>("DefaultCodex").SelectedIndex==1);
        SetCodexRunMode(codexRunMode);
        UpdateOfficialButtonProminence();
        B<Button>("CodexHistoryButton").Visibility = Visibility.Visible;
        B<Button>("OpenTeamCli").Visibility=B<Button>("TeamSetupButton").Visibility;
        if(!sub2Mode||!signedIn)SetDeviceRecovery(false);
        B<Button>("ChangeKeyButton").Content = "服务地址";
        B<Button>("ConnectButton").Content = sub2Mode?"登录 Switchbox":"连接服务";
        B<TextBlock>("ConnectionDetails").Text = sub2Mode
            ?"使用 HTTPS 读取 Switchbox 个人额度，每 60 秒更新。登录会话保存在 Windows 凭据管理器。"
            :"使用 HTTPS 连接 CPA 服务。\n密钥保存在 Windows 凭据管理器。\n每 15 秒自动查询额度，更新时间以上次成功结果为准。";
        Render();
    }
    internal string ServerDraft {get{return B<TextBox>("ServerInput").Text;}}
    internal Task<bool?> ShowCodexEditor(CodexDesktop desktop,bool historyFirst,bool offerDefault=false,
        Func<Sub2QuotaApi.CodexOption,Task<CodexDesktop>> prepare=null,string origin=null,string binding=null,Sub2QuotaApi.CodexOption[] options=null,
        Func<List<CodexDesktop.Chat>> scanChats=null,bool selectAllHistory=false)
    {
        ShowPopup();
        StopSmoothScroll();
        CloseSwitchConfirm();
        ClearKeyDraft();
        editingKey=false;
        B<StackPanel>("SwitchCockpitPage").Visibility=Visibility.Collapsed;
        B<Border>("CockpitDockedFooter").Visibility=Visibility.Collapsed;
        B<StackPanel>("HistoryPage").Visibility=Visibility.Collapsed;
        B<StackPanel>("HomePage").Visibility=Visibility.Collapsed;
        B<StackPanel>("SettingsPage").Visibility=Visibility.Collapsed;
        B<StackPanel>("KeyPage").Visibility=Visibility.Collapsed;
        B<Button>("CodexHistoryButton").Visibility=Visibility.Collapsed;
        B<Button>("SettingsButton").Visibility=Visibility.Collapsed;
        B<Button>("BackButton").Visibility=Visibility.Visible;
        SetHeadingText("连接 Codex",true);
        var result=new TaskCompletionSource<bool?>();
        var flow=new CodexActions(desktop,historyFirst,offerDefault,prepare,origin,binding,options,scanChats,selectAllHistory);
        codexActions=flow;
        codexResult=result;
        flow.Finished+=delegate(bool? action) {if(codexActions==flow)EndCodex(action,true);};
        flow.PreparationFailed+=delegate(Exception error) {
            if(codexActions!=flow)return;
            result.TrySetException(error);
            EndCodex(null,true);
        };
        var page=B<ContentControl>("CodexPage");
        page.Content=flow.View;
        page.Visibility=Visibility.Visible;
        AnimatePageIn(page,true);
        Activate();
        return result.Task;
    }

    private void EndCodex(bool? action,bool restorePage)
    {
        if(codexActions==null)return;
        bool setDefault=action.HasValue && codexActions.MakeTeamDefault;
        codexActions.Close();
        codexActions=null;
        var result=codexResult;
        codexResult=null;
        var page=B<ContentControl>("CodexPage");
        page.Content=null;
        page.Visibility=Visibility.Collapsed;
        if(restorePage) {
            Settings(!action.HasValue);
            if(action.HasValue)Hide();
        }
        if(setDefault&&DefaultCodexChanged!=null)DefaultCodexChanged(true);
        result.TrySetResult(action);
    }

    internal void ShowKeyEditor(string current,string signInNotice=null,string teamOrigin=null)
    {
        EndCodex(null,false);
        CloseSwitchConfirm();
        ShowPopup();ClearKeyDraft();editingKey=true;connectionSignInNotice=signInNotice;
        B<TextBox>("ServerInput").Text=teamOrigin??(sub2Mode?sub2Server??ServiceEndpoint.Sub2Server:signInNotice==null?QuotaApi.BaseUrl:"");
        B<TextBlock>("TeamSignInHelp").Visibility=teamOrigin==null?Visibility.Collapsed:Visibility.Visible;
        B<StackPanel>("SwitchCockpitPage").Visibility=Visibility.Collapsed;
        B<Border>("CockpitDockedFooter").Visibility=Visibility.Collapsed;
        B<StackPanel>("HistoryPage").Visibility=Visibility.Collapsed;
        B<StackPanel>("HomePage").Visibility=Visibility.Collapsed;
        B<StackPanel>("SettingsPage").Visibility=Visibility.Collapsed;
        B<StackPanel>("KeyPage").Visibility=Visibility.Visible;
        B<Button>("BackButton").Visibility=Visibility.Visible;
        B<Button>("SettingsButton").Visibility=Visibility.Collapsed;
        ShowConnectionStep(teamOrigin==null?ConnectionStep.Address:ConnectionStep.Sub2);
        if(connectionSignInNotice!=null)SetKeyError(connectionSignInNotice);
    }

    private void ShowConnectionStep(ConnectionStep step)
    {
        bool forward=step>=connectionStep;
        connectionStep=step;
        bool address=step==ConnectionStep.Address, cpa=step==ConnectionStep.Cpa;
        bool verify=step==ConnectionStep.Verification;
        B<StackPanel>("AddressStep").Visibility=address?Visibility.Visible:Visibility.Collapsed;
        B<StackPanel>("CpaStep").Visibility=cpa?Visibility.Visible:Visibility.Collapsed;
        B<StackPanel>("Sub2Step").Visibility=address||cpa?Visibility.Collapsed:Visibility.Visible;
        B<StackPanel>("Sub2EmailRow").Visibility=verify?Visibility.Collapsed:Visibility.Visible;
        B<TextBlock>("Sub2SecretLabel").Text=verify?"验证器验证码":"密码";
        AutomationProperties.SetName(B<PasswordBox>("Sub2Secret"),verify?"验证器验证码":"Switchbox 密码");
        B<TextBlock>("ConnectionOrigin").Visibility=address?Visibility.Collapsed:Visibility.Visible;
        B<TextBlock>("ConnectionOrigin").Text=address?"":ServerDraft;
        SetHeadingText(address?"服务地址":cpa?"连接 CPA":verify?"验证 Switchbox 登录":"登录 Switchbox",forward);
        B<Button>("SaveKeyButton").Content=address?"下一步":cpa?"连接":verify?"验证":"登录";
        B<Button>("SaveKeyButton").IsEnabled=true;
        B<TextBlock>("KeyError").Visibility=Visibility.Collapsed;
        AnimatePageIn(B<StackPanel>("KeyPage"),forward);
        string field=address?"ServerInput":cpa?"KeyInput":verify?"Sub2Secret":"Sub2Email";
        Dispatcher.BeginInvoke(new Action(delegate {if(editingKey&&IsVisible&&connectionStep==step)B<Control>(field).Focus();}));
    }

    internal void SetKeyError(string message)
    {
        B<TextBlock>("KeyError").Text=message;
        B<TextBlock>("KeyError").Visibility=Visibility.Visible;
    }

    internal void KeySaved(){Settings(false);}

    private void ClearKeyDraft()
    {
        var previous=connectionRequest;
        connectionRequest=null;
        if(previous!=null)previous.Cancel();
        challenge=null;
        B<TextBox>("ServerInput").IsEnabled=true;
        B<PasswordBox>("KeyInput").Clear();
        B<TextBox>("Sub2Email").Clear();
        B<PasswordBox>("Sub2Secret").Clear();
        B<TextBlock>("KeyError").Visibility=Visibility.Collapsed;
    }

    private async Task SubmitConnectionAsync()
    {
        if(!editingKey||connectionRequest!=null)return;
        if(connectionStep==ConnectionStep.Address) {
            string origin;
            try {origin=ServiceEndpoint.Normalize(ServerDraft);}
            catch(ArgumentException){SetKeyError("请输入完整的 HTTPS 服务地址。");return;}
            B<TextBox>("ServerInput").Text=origin;
            if(Brand.CpaOnly) {
                B<TextBlock>("CurrentKeySummary").Text="已在此地址保存过密钥时可留空。";
                ShowConnectionStep(ConnectionStep.Cpa);
            } else if(Brand.MemberOnly) ShowConnectionStep(ConnectionStep.Sub2);
            else await DetectConnectionAsync(origin);
            return;
        }
        if(connectionStep==ConnectionStep.Cpa) {
            if(KeySaveRequested!=null)KeySaveRequested(B<PasswordBox>("KeyInput").Password.Trim(),false);
            return;
        }
        string email=B<TextBox>("Sub2Email").Text.Trim(), secret=B<PasswordBox>("Sub2Secret").Password;
        if(challenge==null&&(email.Length==0||secret.Length==0)) {
            SetKeyError("请输入成员邮箱和密码。");return;
        }
        if(challenge!=null&&(secret.Length!=6||secret.Any(c=>c<'0'||c>'9'))) {
            SetKeyError("请输入验证器生成的 6 位验证码。");return;
        }
        if(AuthenticateSub2==null)return;
        var cancellation=new CancellationTokenSource();
        connectionRequest=cancellation;
        B<PasswordBox>("Sub2Secret").Clear();
        B<Button>("SaveKeyButton").IsEnabled=false;
        B<Button>("SaveKeyButton").Content=challenge==null?"正在登录…":"正在验证…";
        B<TextBlock>("KeyError").Visibility=Visibility.Collapsed;
        try {
            string next=await AuthenticateSub2(ServerDraft,email,secret,challenge,cancellation.Token);
            if(connectionRequest!=cancellation)return;
            challenge=next;
            if(challenge!=null)ShowConnectionStep(ConnectionStep.Verification);
            else if(KeySaveRequested!=null)KeySaveRequested("",true);
        }
        catch(OperationCanceledException){if(connectionRequest==cancellation)SetKeyError("连接超时，请重试。");}
        catch(System.ComponentModel.Win32Exception){if(connectionRequest==cancellation)SetKeyError("Windows 无法保存登录。");}
        catch(HttpRequestException){if(connectionRequest==cancellation)SetKeyError("暂时无法连接 Switchbox。请检查网络和服务地址后重试。");}
        catch(QuotaAuthException error){
            if(error.Unbound&&connectionRequest==cancellation)SetKeyError("当前账号无法访问 Switchbox。请联系团队管理员核对权限。");
            else ShowSub2SignInError(cancellation);
        }
        catch(InvalidOperationException){ShowSub2SignInError(cancellation);}
        catch(ArgumentException){ShowSub2SignInError(cancellation);}
        finally {
            if(connectionRequest==cancellation){
                connectionRequest=null;
                B<Button>("SaveKeyButton").IsEnabled=true;
                B<Button>("SaveKeyButton").Content=challenge==null?"登录":"验证";
            }
            cancellation.Dispose();
        }
    }

    private async Task DetectConnectionAsync(string origin)
    {
        var cancellation=new CancellationTokenSource();
        connectionRequest=cancellation;
        var next=B<Button>("SaveKeyButton");
        var address=B<TextBox>("ServerInput");
        next.IsEnabled=false;
        address.IsEnabled=false;
        next.Content="正在检查…";
        B<TextBlock>("KeyError").Visibility=Visibility.Collapsed;
        try {
            bool sub2=await (DetectSub2??Sub2QuotaApi.DetectAsync)(origin,cancellation.Token);
            if(connectionRequest!=cancellation)return;
            if(sub2) {
                if(connectionSignInNotice==null&&ReuseSub2Session!=null&&ReuseSub2Session(origin)&&KeySaveRequested!=null)
                    KeySaveRequested("",true);
                else {
                    ShowConnectionStep(ConnectionStep.Sub2);
                    if(connectionSignInNotice!=null)SetKeyError(connectionSignInNotice);
                }
            } else {
                B<TextBlock>("CurrentKeySummary").Text="已在此地址保存过密钥时可留空。";
                ShowConnectionStep(ConnectionStep.Cpa);
            }
        } catch(HttpRequestException) {if(connectionRequest==cancellation)SetKeyError("无法识别服务，请检查地址或稍后重试。");}
        catch(System.IO.IOException) {if(connectionRequest==cancellation)SetKeyError("服务连接中断，请重试。");}
        catch(OperationCanceledException) {if(connectionRequest==cancellation)SetKeyError("服务检查超时，请重试。");}
        finally {
            if(connectionRequest==cancellation) {
                connectionRequest=null;
                if(connectionStep==ConnectionStep.Address)next.Content="下一步";
                address.IsEnabled=true;
                next.IsEnabled=true;
            }
            cancellation.Dispose();
        }
    }

    private void ShowSub2SignInError(CancellationTokenSource cancellation)
    {
        if(connectionRequest==cancellation)
            SetKeyError(challenge==null?"登录失败。请检查成员账号和密码。":"验证失败。请检查当前验证码，或返回后重新登录。");
    }
    internal void SetDefaultCodex(bool team)
    {
        suppressingComboSync=true;
        try {B<ComboBox>("DefaultCodex").SelectedIndex=team?1:0;}
        finally {suppressingComboSync=false;}
        B<Button>("OpenDefaultCodex").Content=team?(sub2Mode?"按默认打开 · 团队 Switchbox":"按默认打开 · CPA 代理"):"按默认打开 · 官方 Codex";
    }

    internal void SetReadFeedback(string text)
    {
        B<TextBlock>("FailureText").Text=text;
        B<TextBlock>("FailureText").Foreground=Resource("Muted");
        B<TextBlock>("FailureText").Visibility=string.IsNullOrEmpty(text)?(sub2Mode?Visibility.Collapsed:Visibility.Hidden):Visibility.Visible;
        if(B<StackPanel>("SettingsPage").Visibility==Visibility.Visible)SetSettingsNotice(text);
    }
    private void SetSettingsNotice(string text)
    {
        var notice=B<TextBlock>("SettingsNotice");
        notice.Text=text??"";
        notice.Visibility=string.IsNullOrEmpty(text)?Visibility.Collapsed:Visibility.Visible;
    }
    private bool codexStatusError;
    private void UpdateCodexInfoCardVisibility()
    {
        var card=B<Border>("CodexInfoCard");
        bool hasText=!String.IsNullOrEmpty(B<TextBlock>("CodexStatus").Text);
        bool hasRebind=B<Button>("RebindDevice").Visibility==Visibility.Visible;
        bool hasCockpit=B<Button>("ViewSwitchCockpit").Visibility==Visibility.Visible;
        card.Visibility=(hasText||hasRebind||hasCockpit)?Visibility.Visible:Visibility.Collapsed;
    }
    internal void SetCodexStatus(string text,bool error)
    {
        codexStatusError=error;
        var visibility=String.IsNullOrEmpty(text)?Visibility.Collapsed:Visibility.Visible;
        var status=B<TextBlock>("CodexStatus");
        var homeStatus=B<TextBlock>("HomeCodexStatus");
        status.Text=homeStatus.Text=text??"";
        var fgKey=error?"DangerInk":"Muted";
        status.SetResourceReference(TextBlock.ForegroundProperty,fgKey);
        homeStatus.SetResourceReference(TextBlock.ForegroundProperty,fgKey);
        status.Visibility=B<Button>("CodexStatusLink").Visibility=visibility;
        var card=B<Border>("CodexInfoCard");
        card.SetResourceReference(Border.BorderBrushProperty,error?"DangerBorder":"StatusBorder");
        card.SetResourceReference(Border.BackgroundProperty,error?"DangerSurface":"StatusSurface");
        B<Border>("CodexInfoStripe").SetResourceReference(Border.BackgroundProperty,error?"Danger":"Accent");
        UpdateCodexInfoCardVisibility();
        var historyStatus=B<TextBlock>("HistoryOperationStatus");
        historyStatus.Text=text??"";
        historyStatus.SetResourceReference(TextBlock.ForegroundProperty,fgKey);
        historyStatus.Visibility=visibility;
    }
    private CodexConnection.SpeedView speedView;
    private void RefreshCpaSpeed(bool apply=false)
    {
        if(!Brand.CpaOnly)return;
        var panel=B<StackPanel>("CpaSpeedPanel");
        if(!panel.IsVisible || !panel.IsEnabled){speedView=null;return;}
        var toggle=B<CheckBox>("CpaFastSetting");
        var status=B<TextBlock>("CpaSpeedStatus");
        bool enable=toggle.IsChecked==true;
        toggle.IsEnabled=false;
        toggle.IsChecked=false;
        try {
            string endpoint=QuotaApi.BaseUrl;
            if(String.IsNullOrEmpty(endpoint)){status.Text="请先连接 CPA。";return;}
            var connection=new CodexConnection(CodexConnection.Home(),endpoint);
            if(apply)connection.SetSpeed(speedView,enable);
            speedView=connection.ReadSpeed();
            toggle.IsChecked=speedView.Enabled;
            toggle.IsEnabled=speedView.Supported || speedView.Enabled;
            status.Text=(apply?"已保存 · 重启 Codex 生效\n":"")+speedView.Message;
        } catch(CodexSetupException ex) {status.Text=ex.Message;}
        catch(SystemException) {status.Text="无法确认速度设置，请检查模型目录后重试。";}
    }

    internal void SetCodexBusy(bool value)
    {
        if(Brand.CpaOnly) {
            B<StackPanel>("CpaSpeedPanel").IsEnabled=!value;
            RefreshCpaSpeed();
        }
        foreach(string name in new[]{"TeamSetupButton","OfficialCodexButton","OfficialDeviceLoginButton","AddOfficialAccountButton","RemoveOfficialAccountButton","CodexHistoryButton",
            "OpenLegacyHistory","OpenIndependentChat","CopyLegacyHistory","RecoverHistory","RebindDevice","OpenTeamCli","OpenDefaultCodex",
            "CockpitRetryButton","CockpitRebindButton","CockpitRecoverButton"})
            B<Button>(name).IsEnabled=!value;
        B<ComboBox>("OfficialAccountCombo").IsEnabled=!value;
    }
    private OfficialAccountSlot SelectedOfficialSlot()
    {
        if(officialAccounts==null||officialAccounts.Count==0)return null;
        return officialAccounts.FirstOrDefault(s=>s.Id==selectedOfficialSlotId)
            ?? officialAccounts.FirstOrDefault(s=>s.IsActive)
            ?? officialAccounts[0];
    }
    private void UpdateOfficialAccountSummary()
    {
        var chosen=SelectedOfficialSlot();
        B<TextBlock>("OfficialCodexSub").Text=chosen!=null
            ?("一键切回："+chosen.Label+"（免重登）")
            :"使用个人 ChatGPT 账号登录";
        B<Button>("RemoveOfficialAccountButton").Visibility=chosen!=null?Visibility.Visible:Visibility.Collapsed;
    }
    internal void SetOfficialAccounts(List<OfficialAccountSlot> slots)
    {
        officialAccounts=slots??new List<OfficialAccountSlot>();
        bool hasAny=officialAccounts.Count>0;
        B<TextBlock>("OfficialAccountCount").Text=hasAny?("· "+officialAccounts.Count+" 个"):"· 暂无";
        B<DockPanel>("OfficialAccountsPickerRow").Visibility=hasAny?Visibility.Visible:Visibility.Collapsed;
        B<TextBlock>("OfficialAccountsEmptyHint").Visibility=hasAny?Visibility.Collapsed:Visibility.Visible;
        var combo=B<ComboBox>("OfficialAccountCombo");
        suppressingComboSync=true;
        try {
            combo.ItemsSource=officialAccounts.Select(s=>s.Label).ToList();
            if(hasAny){
                int idx=officialAccounts.FindIndex(s=>s.Id==selectedOfficialSlotId);
                if(idx<0)idx=officialAccounts.FindIndex(s=>s.IsActive);
                if(idx<0)idx=0;
                combo.SelectedIndex=idx;
                selectedOfficialSlotId=officialAccounts[idx].Id;
            }else{
                selectedOfficialSlotId=null;
            }
        } finally { suppressingComboSync=false; }
        UpdateOfficialAccountSummary();
    }
    internal void SetDeviceRecovery(bool value){B<Button>("RebindDevice").Visibility=value?Visibility.Visible:Visibility.Collapsed;UpdateCodexInfoCardVisibility();}
    internal void SetCodexCancelable(bool value){B<Button>("HomeCancelCodex").Visibility=B<Button>("CancelCodex").Visibility=value?Visibility.Visible:Visibility.Collapsed;}
    internal void SetTeamWelcome(bool value){B<Button>("TeamWelcome").Visibility=value?Visibility.Visible:Visibility.Collapsed;}
    private string SwitchQuitBullet(bool targetTeam)
    {
        string proxyName=sub2Mode?"团队 Codex":"CPA Codex";
        if(codexRunMode==CodexRunMode.Team)
            return targetTeam?"当前正在运行"+proxyName+"，将先重启窗口；如有回复正在生成请先等待完成":"当前正在运行"+proxyName+"，切换前将请求其正常退出；如有回复正在生成请先等待完成";
        if(codexRunMode==CodexRunMode.Official)
            return targetTeam?"当前正在运行个人 Codex，切换前将请求其正常退出；如有回复正在生成请先等待完成":"当前正在运行个人 Codex，将先重启窗口；如有回复正在生成请先等待完成";
        return "如 Codex 正在运行，将先请求其正常退出；如有回复正在生成请先等待完成";
    }
    internal void SetCatalogStatus(string text)
    {
        if(!Brand.CpaOnly)return;
        RefreshCpaSpeed();
        var label=B<TextBlock>("CpaSetupSub");
        label.Text=text==null?"使用 CPA 密钥一键配置":text.Split('\n')[0];
        label.ToolTip=text;
    }
    internal void SetCodexRunMode(CodexRunMode mode)
    {
        codexRunMode=mode;
        var badge=B<Border>("CodexRunModeBadge");
        if(mode==CodexRunMode.Stopped){badge.Visibility=Visibility.Collapsed;return;}
        bool isTeam=mode==CodexRunMode.Team;
        string proxyName=sub2Mode?"团队 Codex":"CPA Codex";
        B<System.Windows.Shapes.Ellipse>("CodexRunModeDot").SetResourceReference(System.Windows.Shapes.Shape.FillProperty,isTeam?"Accent":"Warning");
        var label=B<TextBlock>("CodexRunModeText");
        label.Text=isTeam?proxyName:"个人 Codex";
        label.SetResourceReference(TextBlock.ForegroundProperty,isTeam?"Accent":"Muted");
        badge.SetResourceReference(Border.BackgroundProperty,isTeam?"StatusSurface":"Card");
        badge.SetResourceReference(Border.BorderBrushProperty,isTeam?"StatusBorder":"Stroke");
        badge.ToolTip=isTeam?(sub2Mode?"当前运行的 Codex 桌面应用正在使用团队连接":"当前运行的 Codex 桌面应用正在使用 CPA 代理连接"):"当前运行的 Codex 桌面应用正在使用个人官方连接";
        badge.Visibility=Visibility.Visible;
    }
    internal void SetUpdateState(string availableVersion,bool checking,string statusMessage,bool updating=false,int? progressPercent=null)
    {
        availableUpdateVersion=availableVersion;
        var banner=B<Button>("UpdateAvailableBanner");
        var btn=B<Button>("CheckUpdateButton");
        var statusText=B<TextBlock>("UpdateStatusText");
        var progressBar=B<ProgressBar>("UpdateProgressBar");
        var primaryStyle=root.TryFindResource("PrimaryButton") as Style;
        var tonalStyle=root.TryFindResource("TonalButton") as Style;
        if(updating){
            if(primaryStyle!=null)btn.Style=primaryStyle;
            btn.Content=progressPercent.HasValue?("更新中 "+progressPercent.Value+"%"):"请稍候…";
            btn.IsEnabled=false;
            banner.Content=progressPercent.HasValue?("正在下载更新 "+progressPercent.Value+"%…"):(string.IsNullOrEmpty(statusMessage)?"正在安装更新并重启…":statusMessage);
            banner.IsEnabled=false;
            banner.Visibility=Visibility.Visible;
            statusText.Text=string.IsNullOrEmpty(statusMessage)?"正在更新，完成后将自动重启…":statusMessage;
            progressBar.IsIndeterminate=!progressPercent.HasValue;
            if(progressPercent.HasValue)progressBar.Value=progressPercent.Value;
            progressBar.Visibility=Visibility.Visible;
        }else if(!string.IsNullOrEmpty(availableVersion)){
            if(primaryStyle!=null)btn.Style=primaryStyle;
            btn.Content="立即更新";
            btn.IsEnabled=true;
            banner.Content=string.IsNullOrEmpty(statusMessage)?("发现新版本 v"+availableVersion+" · 点击立即更新"):statusMessage;
            banner.IsEnabled=true;
            banner.Visibility=Visibility.Visible;
            statusText.Text=string.IsNullOrEmpty(statusMessage)?("发现新版本 v"+availableVersion+"，点击立即更新并重启"):statusMessage;
            progressBar.Visibility=Visibility.Collapsed;
        }else{
            if(tonalStyle!=null)btn.Style=tonalStyle;
            btn.Content=checking?"检查中…":"检查更新";
            btn.IsEnabled=!checking;
            banner.IsEnabled=true;
            banner.Visibility=Visibility.Collapsed;
            statusText.Text=string.IsNullOrEmpty(statusMessage)?"点击右侧检查最新版本":statusMessage;
            progressBar.Visibility=Visibility.Collapsed;
        }
        statusText.Visibility=Visibility.Visible;
    }
    internal void SetBusy(bool value)
    {
        busy=value;
        B<Button>("RefreshButton").IsEnabled=!busy;
        B<TextBlock>("RefreshLabel").Text=busy?"查询中…":"刷新";
        var rot=root.FindName("RefreshRotate") as RotateTransform;
        if(rot!=null){
            if(busy&&MotionEnabled){
                var spin=new DoubleAnimation(0,360,TimeSpan.FromMilliseconds(850)) {RepeatBehavior=RepeatBehavior.Forever};
                rot.BeginAnimation(RotateTransform.AngleProperty,spin);
            }else{
                rot.BeginAnimation(RotateTransform.AngleProperty,null);
                rot.Angle=0;
            }
        }
        RenderOthers();RenderRouting();
    }
    private void RenderRouting()
    {
        bool supported=data!=null&&data.selection!=null;
        var vis=supported?Visibility.Visible:Visibility.Collapsed;
        B<Border>("RoutingCard").Visibility=vis;
        B<Panel>("RoutingActions").Visibility=vis;
        var main=MainAccount;
        bool manual=supported&&data.selection.mode=="manual";
        var preferred=supported&&manual?data.accounts.FirstOrDefault(a=>a.alias==data.selection.alias):null;
        bool mainIsPinned=manual&&main!=null&&data.selection.alias==main.alias;
        bool mainUsable=main!=null&&AccountPresentation.Usable(main);

        var homeRow=B<DockPanel>("HomeRoutingRow");
        if(supported&&main!=null&&!sub2Mode&&!main.personalQuota){
            homeRow.Visibility=Visibility.Visible;
            var pill=B<Border>("HomeRoutingPill");
            var icon=B<TextBlock>("HomeRoutingIcon");
            var text=B<TextBlock>("HomeRoutingText");
            var btn=B<Button>("HomeRoutingAction");
            if(mainIsPinned){
                icon.Text="\uE735";
                text.Text="当前优先调用";
                pill.SetResourceReference(Border.BackgroundProperty,"StatusSurface");
                pill.SetResourceReference(Border.BorderBrushProperty,"StatusBorder");
                icon.SetResourceReference(TextBlock.ForegroundProperty,"Accent");
                text.SetResourceReference(TextBlock.ForegroundProperty,"Accent");
                btn.Content=busy?"切换中…":"恢复自动";
                btn.Style=(Style)root.Resources["ActionButton"];
                btn.IsEnabled=!busy;
                btn.Visibility=Visibility.Visible;
            }else if(manual&&preferred!=null){
                icon.Text="\uE735";
                text.Text="优先中："+AccountNames.Label(preferred);
                pill.SetResourceReference(Border.BackgroundProperty,"ChipSurface");
                pill.SetResourceReference(Border.BorderBrushProperty,"ChipBorder");
                icon.SetResourceReference(TextBlock.ForegroundProperty,"Accent");
                text.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
                btn.Content=busy?"切换中…":"设为优先";
                btn.Style=(Style)root.Resources["TonalButton"];
                btn.IsEnabled=!busy&&mainUsable;
                btn.Visibility=mainUsable?Visibility.Visible:Visibility.Collapsed;
            }else{
                icon.Text="\uE8AB";
                text.Text="按优先级自动轮询";
                pill.SetResourceReference(Border.BackgroundProperty,"ChipSurface");
                pill.SetResourceReference(Border.BorderBrushProperty,"ChipBorder");
                icon.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
                text.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
                btn.Content=busy?"切换中…":"设为优先";
                btn.Style=(Style)root.Resources["TonalButton"];
                btn.IsEnabled=!busy&&mainUsable;
                btn.Visibility=mainUsable?Visibility.Visible:Visibility.Collapsed;
            }
        }else{
            homeRow.Visibility=Visibility.Collapsed;
        }

        if(!supported)return;
        var tonalStyle=root.Resources["TonalButton"] as Style;
        var actionStyle=root.Resources["ActionButton"] as Style;
        var useBtn=B<Button>("UsePrimaryButton");
        var autoBtn=B<Button>("AutoRouteButton");
        B<TextBlock>("RoutingModeBadgeText").Text=manual?"指定优先":"自动排序";
        B<Border>("RoutingModeBadge").SetResourceReference(Border.BackgroundProperty,manual?"StatusSurface":"ChipSurface");
        B<Border>("RoutingModeBadge").SetResourceReference(Border.BorderBrushProperty,manual?"StatusBorder":"ChipBorder");
        B<TextBlock>("RoutingModeBadgeText").SetResourceReference(TextBlock.ForegroundProperty,manual?"Accent":"Muted");
        B<TextBlock>("RoutingSummaryText").Text=manual&&preferred!=null
            ?("当前策略：优先调用 "+AccountNames.Label(preferred))
            :"当前策略：按账号优先级自动轮询";
        B<TextBlock>("RoutingTargetHint").Text=main!=null
            ?("当前查看账号："+AccountNames.Label(main)+(mainIsPinned?"（已是优先）":""))
            :"尚未选择账号";

        useBtn.Style=(mainIsPinned?tonalStyle:actionStyle);
        useBtn.FontWeight=mainIsPinned?FontWeights.SemiBold:FontWeights.Normal;
        useBtn.Content=mainIsPinned?"✓ 已优先此账号":"优先使用此账号";
        useBtn.IsEnabled=!busy&&supported&&mainUsable&&!mainIsPinned;
        autoBtn.Style=(!manual?tonalStyle:actionStyle);
        autoBtn.FontWeight=!manual?FontWeights.SemiBold:FontWeights.Normal;
        autoBtn.Content=!manual?"✓ 自动排序中":"恢复自动排序";
        autoBtn.IsEnabled=!busy&&supported&&manual;
    }
    internal void SetStatus(string text,bool error)
    {
        if(error){B<TextBlock>("FailureText").Foreground=Resource("Warning");B<TextBlock>("FailureText").Text=text;B<TextBlock>("FailureText").Visibility=Visibility.Visible;if(B<StackPanel>("SettingsPage").Visibility==Visibility.Visible)SetSettingsNotice(text);}
        else SetSettingsNotice(text);
    }
    private void Render()
    {
        var a=MainAccount;bool empty=a==null;
        bool personal=!empty&&a.personalQuota;
        var ledger=empty?null:a.teamBalance;
        B<StackPanel>("TeamBudgetPanel").Visibility=ledger==null?Visibility.Collapsed:Visibility.Visible;
        if(ledger!=null)RenderTeamBudget(ledger,a.teamLastUpstream);
        else RenderLastUpstreamAccount(null);
        bool compact=sub2Mode||personal;
        if(B<StackPanel>("HomePage").Visibility==Visibility.Visible)
            B<TextBlock>("Heading").Text=compact?Brand.QuotaTitle:"Codex 额度";
        B<DockPanel>("AccountHeader").Visibility=ledger!=null?Visibility.Collapsed:Visibility.Visible;
        B<Border>("StateBadge").Visibility=personal?Visibility.Collapsed:Visibility.Visible;
        B<Grid>("Metrics").Margin=new Thickness(0,personal?0:metricsGap,0,0);
        B<TextBlock>("WeekValue").SetResourceReference(TextBlock.FontSizeProperty,personal?"FontPersonalPct":"FontCpaPct");
        var refresh=B<Button>("RefreshButton");
        Grid.SetRowSpan(refresh,compact?1:2);
        refresh.VerticalAlignment=VerticalAlignment.Center;
        refresh.ToolTip=compact?"刷新个人额度":"刷新当前主账号额度，查询期间可继续浏览或收起窗口";
        var feedback=B<TextBlock>("FailureText");
        if(feedback.Visibility!=Visibility.Visible)
            feedback.Visibility=sub2Mode?Visibility.Collapsed:Visibility.Hidden;
        B<Border>("MainCard").InvalidateMeasure();
        B<TextBlock>("AccountName").ToolTip=empty?null:AccountNames.Label(a);
        B<TextBlock>("AccountName").Text=empty?(paused?"等待 Codex":sourceConnected?"正在读取额度…":compact?"尚未连接":"还没有账号"):personal?"暂无额度":AccountNames.Label(a);
        B<TextBlock>("AccountState").Text=empty?(paused?"已暂停":sourceConnected?"请稍候":sub2Mode?"请登录 Switchbox 成员账号":"在设置中连接你的密钥"):AccountPresentation.State(a);
        B<TextBlock>("AccountState").Foreground=!empty&&AccountPresentation.Usable(a)?Resource("Accent"):Resource("Muted");
        B<System.Windows.Shapes.Ellipse>("StateDot").Fill=!empty&&AccountPresentation.Usable(a)?Resource("Accent"):Resource("Muted");
        B<System.Windows.Controls.Border>("StateBadge").Background=Brush(!empty&&AccountPresentation.Usable(a)?(Brand.CpaOnly?(light?"#F0F6FE":"#1C2E42"):(light?"#EAF2ED":"#1B2923")):(light?"#EFEFEA":"#232825"));
        if(ledger==null)B<Border>("HeroAmbientGlow").SetResourceReference(Border.BackgroundProperty,"HeroGlowAccent");
        B<Grid>("Metrics").Visibility=empty||!a.supported||personal?Visibility.Collapsed:Visibility.Visible;
        B<TextBlock>("UnavailableHint").Visibility=!empty&&(!a.supported||!AccountPresentation.Usable(a))?Visibility.Visible:Visibility.Collapsed;
        B<TextBlock>("UnavailableHint").Text=empty?"":AccountPresentation.UnavailableHint(a);
        string updated=empty?(paused?"Codex 启动后自动更新":sourceConnected?"正在同步额度":"尚未连接"):AccountPresentation.Updated(a.lastSuccessAt);
        var updatedText=B<TextBlock>("UpdatedText");
        updatedText.Text=compact?updated.Replace("额度更新于 ","更新于 "):updated;
        updatedText.TextWrapping=compact?TextWrapping.Wrap:TextWrapping.NoWrap;
        string cache=empty?"":AccountPresentation.CacheState(a);
        if(!empty&&a.personalQuota&&cache.Length==0&&ledger==null)cache=a.quotaNote??"";
        bool warning=cache.Length>0;
        if(!empty&&!warning&&ledger==null)cache=AccountPresentation.TrialNote(a);
        var cacheNote=B<TextBlock>("CacheNote");
        Grid.SetColumnSpan(cacheNote,compact?2:1);
        cacheNote.Text=cache;
        cacheNote.TextWrapping=compact?TextWrapping.Wrap:TextWrapping.NoWrap;
        cacheNote.TextTrimming=compact?TextTrimming.None:TextTrimming.CharacterEllipsis;
        cacheNote.Visibility=cache.Length==0?Visibility.Collapsed:Visibility.Visible;
        B<TextBlock>("CacheNote").Foreground=Resource(warning?"Warning":"Muted");
        B<Button>("ConnectButton").Visibility=(empty&&!sourceConnected)?Visibility.Visible:Visibility.Collapsed;
        B<Button>("SaveNoteButton").IsEnabled=data!=null&&data.accounts.Any(account=>!account.personalQuota&&account.alias==noteAlias);
        if(!empty){
            B<StackPanel>("FiveMetric").Visibility=a.fiveHour==null?Visibility.Collapsed:Visibility.Visible;
            B<Grid>("Metrics").RowDefinitions[1].Height=new GridLength(a.fiveHour==null?0:metricsGap);
            B<TextBlock>("WeekTitle").Text=personal?"本周期剩余":string.IsNullOrEmpty(a.trialGuard)?"周额度":"共享周剩余";
            Metric("Five",a,a.fiveHour);Metric("Week",a,a.weekly);
        }
        RenderOthers();
        RenderRouting();
    }
    private static string Units(long? value){return value.HasValue?value.Value.ToString("N0"):"—";}
    private void RenderLastUpstreamAccount(Sub2QuotaApi.LastUpstreamAccount lastUpstream)
    {
        var row=B<Grid>("TeamLastUpstreamRow");
        var value=B<TextBlock>("TeamLastUpstreamValue");
        if(lastUpstream==null){
            row.Visibility=Visibility.Collapsed;
            value.Text="";
            value.ToolTip=null;
            row.ToolTip=null;
            return;
        }
        string display;
        if(!lastUpstream.has_usage){
            display="暂无使用记录";
            value.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        }else{
            string alias=String.IsNullOrWhiteSpace(lastUpstream.public_alias)?"":lastUpstream.public_alias.Trim();
            display=alias.Length>0?alias:"团队账号";
            value.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
        }
        value.Text=display;
        string tip="最近一次请求使用的账号："+display;
        value.ToolTip=tip;
        row.ToolTip=tip;
        row.Visibility=Visibility.Visible;
    }
    private void RenderTeamBudget(Sub2QuotaApi.Balance balance, Sub2QuotaApi.LastUpstreamAccount lastUpstream)
    {
        double limit=balance.limit.GetValueOrDefault();
        bool assigned=limit>0;
        long available=balance.available.GetValueOrDefault();
        long frozen=balance.frozen.GetValueOrDefault();
        bool exhausted=assigned&&available<=0;
        double remaining=assigned?Math.Max(0,Math.Min(100,100*available/limit)):0;
        double frozenShare=assigned?Math.Max(0,Math.Min(100-remaining,100*frozen/limit)):0;
        var columns=B<Grid>("TeamRail").ColumnDefinitions;
        columns[0].Width=new GridLength(remaining,GridUnitType.Star);
        columns[1].Width=new GridLength(frozenShare,GridUnitType.Star);
        columns[2].Width=new GridLength(100-remaining-frozenShare,GridUnitType.Star);
        if(assigned&&MotionEnabled&&(Math.Abs(remaining-lastRailRemaining)>0.2||Math.Abs(frozenShare-lastRailFrozen)>0.2)){
            var rs=root.FindName("TeamRailScale") as ScaleTransform;
            if(rs!=null){
                var anim=new DoubleAnimation(0.94,1.0,TimeSpan.FromMilliseconds(240)) {EasingFunction=new CubicEase {EasingMode=EasingMode.EaseOut}};
                anim.Completed+=delegate {rs.BeginAnimation(ScaleTransform.ScaleXProperty,null);rs.ScaleX=1;};
                rs.BeginAnimation(ScaleTransform.ScaleXProperty,anim);
            }
        }
        lastRailRemaining=remaining;lastRailFrozen=frozenShare;
        B<Border>("TeamRailFrame").Visibility=assigned?Visibility.Visible:Visibility.Collapsed;
        B<WrapPanel>("TeamRailLegend").Visibility=assigned?Visibility.Visible:Visibility.Collapsed;
        B<StackPanel>("TeamFrozenLegend").Visibility=frozen>0?Visibility.Visible:Visibility.Collapsed;
        B<TextBlock>("TeamOccupiedLegend").Text=frozen>0?"其他已占用":"已占用";
        B<TextBlock>("TeamPercent").Text=assigned?remaining.ToString("0.#")+"%":"—";
        B<TextBlock>("TeamAvailable").Text=Units(balance.available);
        var amountKey=exhausted?"Danger":"Accent";
        B<TextBlock>("TeamPercent").SetResourceReference(TextBlock.ForegroundProperty,amountKey);
        B<TextBlock>("TeamAvailable").SetResourceReference(TextBlock.ForegroundProperty,amountKey);
        string statusText=!assigned?"未分配":exhausted?"额度不足":frozen>0?"含冻结":"运行正常";
        string statusTone=!assigned?"Muted":exhausted?"Danger":frozen>0?"Warning":"Accent";
        string pillBg=!assigned?"RowSurface":exhausted?"DangerSurface":frozen>0?"WarnSurface":"StatusSurface";
        string pillBd=!assigned?"RowBorder":exhausted?"DangerBorder":frozen>0?"WarnBorder":"StatusBorder";
        string glowKey=exhausted?"HeroGlowDanger":frozen>0?"HeroGlowWarn":"HeroGlowAccent";
        B<TextBlock>("TeamStatusText").Text=statusText;
        B<TextBlock>("TeamStatusText").SetResourceReference(TextBlock.ForegroundProperty,statusTone);
        B<System.Windows.Shapes.Ellipse>("TeamStatusDot").SetResourceReference(System.Windows.Shapes.Shape.FillProperty,statusTone);
        B<Border>("TeamStatusPill").SetResourceReference(Border.BackgroundProperty,pillBg);
        B<Border>("TeamStatusPill").SetResourceReference(Border.BorderBrushProperty,pillBd);
        B<Border>("HeroAmbientGlow").SetResourceReference(Border.BackgroundProperty,glowKey);
        B<TextBlock>("TeamReset").Text=AccountPresentation.Reset(balance.ends_at,true);
        RenderLastUpstreamAccount(lastUpstream);
        B<TextBlock>("TeamBudgetNote").Text=!assigned?"本周期尚未分配额度。":exhausted?
            (frozen>0?"额度不足，含 "+Units(frozen)+" 待核对冻结。可展开账本，或联系团队管理员。":"本周期可用额度不足，请联系团队管理员。"):
            (frozen>0?"有 "+Units(frozen)+" token 冻结待核对。":"");
        var alert=B<Border>("TeamBudgetAlert");
        alert.Visibility=!assigned||exhausted||frozen>0?Visibility.Visible:Visibility.Collapsed;
        alert.SetResourceReference(Border.BorderBrushProperty,exhausted?"DangerBorder":"WarnBorder");
        alert.SetResourceReference(Border.BackgroundProperty,exhausted?"DangerSurface":"WarnSurface");
        B<Border>("TeamBudgetStripe").SetResourceReference(Border.BackgroundProperty,exhausted?"Danger":"Warning");
        B<TextBlock>("TeamLimitUnits").Text=Units(balance.limit);
        B<TextBlock>("TeamUsedUnits").Text=Units(balance.used);
        B<TextBlock>("TeamReservedUnits").Text=Units(balance.reserved);
        B<TextBlock>("TeamReservedLabel").Text=balance.inflight.HasValue?"在途预占（"+balance.inflight.Value+" 笔）":"在途预占";
        B<TextBlock>("TeamFrozenUnits").Text=Units(balance.frozen);
        B<TextBlock>("TeamLedgerValues").Text=Units(balance.available);
        B<TextBlock>("TeamLedgerValues").SetResourceReference(TextBlock.ForegroundProperty,amountKey);
    }
    private void Metric(string prefix,QuotaAccount a,QuotaWindow w)
    {
        var color=QuotaBrush(a,w);B<TextBlock>(prefix+"Value").Text=AccountPresentation.Percent(w);B<TextBlock>(prefix+"Value").Foreground=color;
        var bar=B<ProgressBar>(prefix+"Bar");
        bar.Foreground=color;
        double nextVal=w==null||!w.remainingPercent.HasValue?0:Math.Max(0,Math.Min(100,w.remainingPercent.Value));
        if(MotionEnabled&&Math.Abs(bar.Value-nextVal)>0.5){
            var anim=new DoubleAnimation(bar.Value,nextVal,TimeSpan.FromMilliseconds(260)) {EasingFunction=new CubicEase {EasingMode=EasingMode.EaseOut}};
            anim.Completed+=delegate {bar.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty,null);bar.Value=nextVal;};
            bar.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty,anim);
        }else{
            bar.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty,null);
            bar.Value=nextVal;
        }
        B<TextBlock>(prefix+"Reset").Text=AccountPresentation.Reset(w==null?null:w.resetAt,a.personalQuota);
    }
    private TextBlock Text(string value,string sizeKey,bool muted)
    {
        var block=new TextBlock {Text=value,TextTrimming=TextTrimming.CharacterEllipsis};
        block.SetResourceReference(TextBlock.FontSizeProperty,sizeKey);
        block.SetResourceReference(TextBlock.ForegroundProperty,muted?"Muted":"Ink");
        return block;
    }
    private void RenderOthers()
    {
        var main=MainAccount;var list=B<StackPanel>("AccountRows");
        var others=data==null?new List<QuotaAccount>():data.accounts.Where(a=>main==null||a.alias!=main.alias).ToList();
        int total=data==null?0:data.accounts.Count;
        bool manual=data!=null&&data.selection!=null&&data.selection.mode=="manual";
        var preferred=manual?data.accounts.FirstOrDefault(a=>a.alias==data.selection.alias):null;
        string headerText=others.Count==0?"账号池":("账号池（共 "+total+" 个"+(manual&&preferred!=null?(" · 优先 "+AccountNames.Label(preferred)):" · 自动轮询")+"）");
        var otherExp=B<Expander>("OtherAccounts");
        otherExp.Header=headerText;
        otherExp.Visibility=others.Count==0?Visibility.Collapsed:Visibility.Visible;
        if(others.Count>0&&!otherAccountsAutoExpanded&&!sub2Mode){
            otherAccountsAutoExpanded=true;
            otherExp.IsExpanded=true;
        }
        list.Children.Clear();
        foreach(var a in others){
            string alias=a.alias;
            bool usable=AccountPresentation.Usable(a);
            bool isPinned=manual&&data.selection.alias==alias;

            var card=new System.Windows.Controls.Border {
                CornerRadius=new CornerRadius(8),
                BorderThickness=new Thickness(1),
                Padding=new Thickness(11,8,10,8),
                Margin=new Thickness(0,0,0,6),
                Cursor=Cursors.Hand,
                ToolTip="点击切换主卡片查看此账号详情"
            };
            card.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty,isPinned?"StatusSurface":"RowSurface");
            card.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty,isPinned?"StatusBorder":"RowStroke");
            card.MouseEnter+=delegate {if(!isPinned)card.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty,"RowHover");};
            card.MouseLeave+=delegate {card.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty,isPinned?"StatusSurface":"RowSurface");};
            card.MouseLeftButtonUp+=delegate(object sender,MouseButtonEventArgs e){
                var src=e.OriginalSource as DependencyObject;
                if(src!=null&&FindAncestor<Button>(src)!=null)return;
                if(AccountSelected!=null)AccountSelected(alias);
            };

            var rowGrid=new Grid();
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(1,GridUnitType.Star)});
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition {Width=GridLength.Auto});

            var left=new StackPanel {VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,10,0)};
            var titleRow=new StackPanel {Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            var dot=new System.Windows.Shapes.Ellipse {Width=6,Height=6,Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Center};
            dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,usable?"Accent":"Muted");
            titleRow.Children.Add(dot);
            var nameText=Text(AccountNames.Label(a),"FontNote",false);
            nameText.FontWeight=FontWeights.SemiBold;
            nameText.MaxWidth=isPinned?126:164;
            nameText.ToolTip=AccountNames.Label(a);
            titleRow.Children.Add(nameText);
            if(isPinned){
                var pinBadge=new System.Windows.Controls.Border {CornerRadius=new CornerRadius(6),BorderThickness=new Thickness(0.75),Padding=new Thickness(6,1.5,6,1.5),Margin=new Thickness(6,0,0,0),VerticalAlignment=VerticalAlignment.Center};
                pinBadge.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty,"TonalBg");
                pinBadge.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty,"TonalBorder");
                var pinTxt=new TextBlock {Text="★ 优先",FontSize=9.5,FontWeight=FontWeights.SemiBold};
                pinTxt.SetResourceReference(TextBlock.ForegroundProperty,"TonalInk");
                pinBadge.Child=pinTxt;
                titleRow.Children.Add(pinBadge);
            }
            left.Children.Add(titleRow);

            string summary=AccountPresentation.Summary(a);
            string stateStr=AccountPresentation.State(a);
            string subLine=a.supported?(summary+" · "+stateStr):stateStr;
            var subText=Text(subLine,"FontCaption",true);
            subText.Margin=new Thickness(12,3,0,0);
            subText.ToolTip=subLine;
            left.Children.Add(subText);
            rowGrid.Children.Add(left);

            if(data.selection!=null&&(isPinned||usable)){
                var actBtn=new Button {
                    VerticalAlignment=VerticalAlignment.Center,
                    Padding=new Thickness(10,4,10,4),
                    MinHeight=26,
                    FontSize=11,
                    IsEnabled=!busy,
                    Content=isPinned?"恢复自动":"设为优先",
                    Style=(Style)root.Resources[isPinned?"ActionButton":"TonalButton"]
                };
                actBtn.Click+=delegate(object sender,RoutedEventArgs e){
                    e.Handled=true;
                    if(busy||PreferAccountRequested==null)return;
                    actBtn.Content="切换中…";
                    PreferAccountRequested(isPinned?null:alias);
                };
                Grid.SetColumn(actBtn,1);
                rowGrid.Children.Add(actBtn);
            }

            card.Child=rowGrid;
            list.Children.Add(card);
        }
    }
    private static T FindAncestor<T>(DependencyObject current) where T:DependencyObject
    {
        for(var d=current;d!=null;d=d is Visual?VisualTreeHelper.GetParent(d):LogicalTreeHelper.GetParent(d)){
            var match=d as T;
            if(match!=null)return match;
        }
        return null;
    }
    internal void ShowSettings(){ShowPopup();if(codexActions==null)Settings(true);}

    internal void ShowHistory()
    {
        ShowPopup();
        StopSmoothScroll();
        CloseSwitchConfirm();
        if(codexActions!=null)return;
        Settings(false);
        B<StackPanel>("SwitchCockpitPage").Visibility=Visibility.Collapsed;
        B<Border>("CockpitDockedFooter").Visibility=Visibility.Collapsed;
        B<StackPanel>("HomePage").Visibility=Visibility.Collapsed;
        B<StackPanel>("HistoryPage").Visibility=Visibility.Visible;
        AnimatePageIn(B<StackPanel>("HistoryPage"),true);
        B<Button>("CodexHistoryButton").Visibility=Visibility.Collapsed;
        SetHeadingText("聊天记录",true);
        B<Button>("SettingsButton").Visibility=Visibility.Collapsed;
        B<Button>("BackButton").Visibility=Visibility.Visible;
        string home;
        try {home=CodexConnection.Home();}
        catch(SystemException) {
            B<TextBlock>("HistoryStatus").Text="无法识别本机 Codex 历史目录，请检查 CODEX_HOME 设置。";
            B<Button>("RecoverHistory").Visibility=B<Button>("OpenLegacyHistory").Visibility=Visibility.Collapsed;
            return;
        }
        bool pending=CodexConnection.HasPendingHistory(home);
        bool legacyPending=false;
        if(Brand.MemberOnly){
            try {legacyPending=CodexConnection.HasPendingHistory(CodexConnection.PersonalHome());}
            catch(InvalidOperationException) { }
        }
        bool legacy=(Directory.Exists(Path.Combine(home,"sub2-team.v2"))||Directory.Exists(Path.Combine(home,"sub2-team.clean")));
        string sqliteHome=Environment.GetEnvironmentVariable("CODEX_SQLITE_HOME");
        B<TextBlock>("HistoryStatus").Text=!String.IsNullOrEmpty(sqliteHome)&&!String.Equals(sqliteHome,home,StringComparison.OrdinalIgnoreCase)
            ?"当前设有独立历史数据库路径。可使用旧版独立聊天入口。"
            :pending?"上次切换有待恢复记录。关闭正在使用该历史的 Codex 后可恢复。"
            :legacyPending?"旧版 Codex 有未完成的切换。恢复前会请你确认。":"没有待恢复的切换记录。";
        B<Button>("RecoverHistory").Visibility=pending||legacyPending?Visibility.Visible:Visibility.Collapsed;
        B<Button>("OpenLegacyHistory").Visibility=legacy?Visibility.Visible:Visibility.Collapsed;
        B<Button>("CopyLegacyHistory").Visibility=B<Button>("TeamSetupButton").Visibility;
        B<Button>("OpenIndependentChat").Visibility=B<Button>("TeamSetupButton").Visibility;
        B<Button>("BackButton").Focus();
    }
    internal void RefreshVisibleHistory()
    {
        if(B<StackPanel>("HistoryPage").Visibility==Visibility.Visible)ShowHistory();
    }

    internal void RequestConfirmedSwitch(string title,string subtitle,string[] bullets,Action onConfirm)
    {
        if(ServiceEndpoint.SkipCodexSwitchConfirm){if(onConfirm!=null)onConfirm();return;}
        ShowSwitchConfirm(title,subtitle,bullets,onConfirm);
    }

    internal void ShowSwitchConfirm(string title,string subtitle,string[] bullets,Action onConfirm)
    {
        pendingSwitchAction=onConfirm;
        confirmOpen=true;
        B<TextBlock>("ConfirmTitle").Text=title??"确认切换 Codex";
        B<TextBlock>("ConfirmSubtitle").Text=subtitle??"切换期间将实时展示执行进程与排查信息";
        var panel=B<StackPanel>("ConfirmBullets");
        panel.Children.Clear();
        if(bullets!=null){
            for(int i=0;i<bullets.Length;i++){
                var row=new DockPanel {Margin=new Thickness(0,i==0?0:4,0,0)};
                var dot=new TextBlock {Text="•",FontWeight=FontWeights.Bold,Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Top};
                dot.SetResourceReference(TextBlock.FontSizeProperty,"FontCaption");
                dot.SetResourceReference(TextBlock.ForegroundProperty,"Accent");
                DockPanel.SetDock(dot,Dock.Left);
                var txt=new TextBlock {Text=bullets[i],TextWrapping=TextWrapping.Wrap};
                txt.SetResourceReference(TextBlock.FontSizeProperty,"FontCaption");
                txt.SetResourceReference(TextBlock.LineHeightProperty,"LineHeightCaption");
                txt.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
                row.Children.Add(dot);row.Children.Add(txt);
                panel.Children.Add(row);
            }
        }
        B<CheckBox>("ConfirmSkipCheck").IsChecked=false;
        B<DockPanel>("MainDock").IsEnabled=false;
        var overlay=B<Grid>("SwitchConfirmOverlay");
        overlay.Visibility=Visibility.Visible;
        if(MotionEnabled){
            overlay.Opacity=0;
            overlay.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(140)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}});
            var sc=root.FindName("ConfirmModalScale") as ScaleTransform;
            if(sc!=null){
                var ease=new ExponentialEase{Exponent=4,EasingMode=EasingMode.EaseOut};
                sc.BeginAnimation(ScaleTransform.ScaleXProperty,new DoubleAnimation(0.95,1.0,TimeSpan.FromMilliseconds(180)){EasingFunction=ease});
                sc.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation(0.95,1.0,TimeSpan.FromMilliseconds(180)){EasingFunction=ease});
            }
        }else{
            overlay.BeginAnimation(OpacityProperty,null);overlay.Opacity=1;
            var sc=root.FindName("ConfirmModalScale") as ScaleTransform;
            if(sc!=null){sc.BeginAnimation(ScaleTransform.ScaleXProperty,null);sc.BeginAnimation(ScaleTransform.ScaleYProperty,null);sc.ScaleX=1;sc.ScaleY=1;}
        }
        B<Button>("ConfirmProceedButton").Focus();
    }

    private void CloseSwitchConfirm()
    {
        if(!confirmOpen)return;
        confirmOpen=false;
        pendingSwitchAction=null;
        B<DockPanel>("MainDock").IsEnabled=true;
        var overlay=B<Grid>("SwitchConfirmOverlay");
        overlay.BeginAnimation(OpacityProperty,null);
        overlay.Opacity=1;
        overlay.Visibility=Visibility.Collapsed;
    }

    private void ConfirmProceedSwitch()
    {
        if(!confirmOpen)return;
        if(B<CheckBox>("ConfirmSkipCheck").IsChecked==true){
            try{ServiceEndpoint.SkipCodexSwitchConfirm=true;}catch(SystemException){}
            B<CheckBox>("ConfirmSwitchSetting").IsChecked=false;
        }
        var action=pendingSwitchAction;
        CloseSwitchConfirm();
        if(action!=null)action();
    }

    internal void ShowSwitchCockpit(SwitchSession session)
    {
        if(session==null)return;
        if(cockpitSession!=session){
            if(cockpitSession!=null)cockpitSession.Changed-=OnCockpitSessionChanged;
            cockpitSession=session;
            cockpitAutoExpandedFailure=false;
            cockpitSession.Changed+=OnCockpitSessionChanged;
        }
        ShowPopup();
        StopSmoothScroll();
        CloseSwitchConfirm();
        EndCodex(null,false);
        ClearKeyDraft();editingKey=false;
        B<ScrollViewer>("PageScroll").ScrollToTop();
        B<StackPanel>("HomePage").Visibility=Visibility.Collapsed;
        B<StackPanel>("SettingsPage").Visibility=Visibility.Collapsed;
        B<StackPanel>("HistoryPage").Visibility=Visibility.Collapsed;
        B<StackPanel>("KeyPage").Visibility=Visibility.Collapsed;
        B<ContentControl>("CodexPage").Visibility=Visibility.Collapsed;
        bool wasCockpit=B<StackPanel>("SwitchCockpitPage").Visibility==Visibility.Visible;
        B<StackPanel>("SwitchCockpitPage").Visibility=Visibility.Visible;
        B<Border>("CockpitDockedFooter").Visibility=Visibility.Visible;
        if(!wasCockpit)AnimatePageIn(B<StackPanel>("SwitchCockpitPage"),true);
        B<Button>("CodexHistoryButton").Visibility=Visibility.Collapsed;
        B<Button>("SettingsButton").Visibility=Visibility.Collapsed;
        B<Button>("BackButton").Visibility=Visibility.Visible;
        B<Button>("ViewSwitchCockpit").Visibility=Visibility.Visible;
        UpdateCodexInfoCardVisibility();
        SetHeadingText("切换进程",!wasCockpit);
        B<Expander>("CockpitLogExpander").IsExpanded=session.State==SwitchRunState.Failed;
        EnsureCockpitTimer();
        RenderCockpit();
    }

    private void OnCockpitSessionChanged()
    {
        if(closing)return;
        if(Dispatcher.CheckAccess())RenderCockpit();
        else Dispatcher.BeginInvoke(new Action(delegate {if(!closing)RenderCockpit();}));
    }

    private void EnsureCockpitTimer()
    {
        if(cockpitTimer==null){
            cockpitTimer=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromMilliseconds(500)};
            cockpitTimer.Tick+=delegate {
                if(closing||cockpitSession==null||cockpitSession.State!=SwitchRunState.Running){
                    if(cockpitTimer!=null)cockpitTimer.Stop();
                    return;
                }
                UpdateCockpitLiveBadge();
            };
        }
        if(cockpitSession!=null&&cockpitSession.State==SwitchRunState.Running)cockpitTimer.Start();
        else cockpitTimer.Stop();
    }

    private void UpdateCockpitLiveBadge()
    {
        if(cockpitSession==null)return;
        var s=cockpitSession;
        string elapsed=SwitchSession.FormatElapsed(s.Elapsed);
        B<TextBlock>("CockpitBadgeText").Text=
            s.State==SwitchRunState.Running?string.Format("{0}/{1} · {2}",s.ActiveStepNumber,s.Steps.Count,elapsed):
            s.State==SwitchRunState.Succeeded?"完成 · "+elapsed:
            s.State==SwitchRunState.Failed?string.Format("第 {0} 步失败",s.ActiveStepNumber):
            "已取消 · "+elapsed;
    }

    private void RenderCockpit()
    {
        if(cockpitSession==null||root==null)return;
        var s=cockpitSession;
        B<TextBlock>("CockpitTitle").Text=s.StatusHeadline;
        B<TextBlock>("CockpitSubtitle").Text=s.TargetSummary;
        B<TextBlock>("CockpitPathHint").Text="目录 "+s.ConfigPathHint;
        UpdateCockpitLiveBadge();

        double pct=Math.Max(6.0,Math.Min(100.0,Math.Round(s.ProgressRatio*100.0)));
        ((ColumnDefinition)root.FindName("CockpitProgDone")).Width=new GridLength(pct,GridUnitType.Star);
        ((ColumnDefinition)root.FindName("CockpitProgRest")).Width=new GridLength(Math.Max(0.0,100.0-pct),GridUnitType.Star);

        string glowKey=s.State==SwitchRunState.Failed?"HeroGlowDanger":s.State==SwitchRunState.Cancelled?"HeroGlowWarn":"HeroGlowAccent";
        string barKey=s.State==SwitchRunState.Failed?"Danger":s.State==SwitchRunState.Cancelled?"Warning":"Accent";
        B<Border>("CockpitGlow").SetResourceReference(Border.BackgroundProperty,glowKey);
        B<Border>("CockpitProgressFill").SetResourceReference(Border.BackgroundProperty,barKey);

        var pill=B<Border>("CockpitStepPill");
        var badgeTxt=B<TextBlock>("CockpitBadgeText");
        var iconBg=B<Border>("CockpitStateBadge");
        var iconGlyph=B<TextBlock>("CockpitStateIcon");
        var rot=root.FindName("CockpitSpin") as RotateTransform;
        if(s.State==SwitchRunState.Running){
            pill.SetResourceReference(Border.BackgroundProperty,"StatusSurface");
            pill.SetResourceReference(Border.BorderBrushProperty,"StatusBorder");
            badgeTxt.SetResourceReference(TextBlock.ForegroundProperty,"Accent");
            iconBg.SetResourceReference(Border.BackgroundProperty,"TonalBg");
            iconGlyph.Text="\uE895";
            iconGlyph.SetResourceReference(TextBlock.ForegroundProperty,"Accent");
            if(rot!=null&&MotionEnabled){
                if(!cockpitSpinning){
                    cockpitSpinning=true;
                    rot.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(0,360,TimeSpan.FromMilliseconds(1100)){RepeatBehavior=RepeatBehavior.Forever});
                }
            }else if(rot!=null){
                cockpitSpinning=false;
                rot.BeginAnimation(RotateTransform.AngleProperty,null);rot.Angle=0;
            }
            EnsureCockpitTimer();
        }else{
            cockpitSpinning=false;
            if(rot!=null){rot.BeginAnimation(RotateTransform.AngleProperty,null);rot.Angle=0;}
            if(cockpitTimer!=null)cockpitTimer.Stop();
            if(s.State==SwitchRunState.Succeeded){
                pill.SetResourceReference(Border.BackgroundProperty,"StatusSurface");
                pill.SetResourceReference(Border.BorderBrushProperty,"StatusBorder");
                badgeTxt.SetResourceReference(TextBlock.ForegroundProperty,"Accent");
                iconBg.SetResourceReference(Border.BackgroundProperty,"Accent");
                iconGlyph.Text="\uE73E";
                iconGlyph.SetResourceReference(TextBlock.ForegroundProperty,"CheckInk");
            }else if(s.State==SwitchRunState.Failed){
                pill.SetResourceReference(Border.BackgroundProperty,"DangerSurface");
                pill.SetResourceReference(Border.BorderBrushProperty,"DangerBorder");
                badgeTxt.SetResourceReference(TextBlock.ForegroundProperty,"DangerInk");
                iconBg.SetResourceReference(Border.BackgroundProperty,"Danger");
                iconGlyph.Text="\uE711";
                iconGlyph.SetResourceReference(TextBlock.ForegroundProperty,"PrimaryInk");
            }else{
                pill.SetResourceReference(Border.BackgroundProperty,"WarnSurface");
                pill.SetResourceReference(Border.BorderBrushProperty,"WarnBorder");
                badgeTxt.SetResourceReference(TextBlock.ForegroundProperty,"Warning");
                iconBg.SetResourceReference(Border.BackgroundProperty,"WarnSurface");
                iconGlyph.Text="\uE894";
                iconGlyph.SetResourceReference(TextBlock.ForegroundProperty,"Warning");
            }
        }

        RenderCockpitSteps(s);

        var trouble=B<Border>("CockpitTroubleshootCard");
        bool failed=s.State==SwitchRunState.Failed;
        trouble.Visibility=failed?Visibility.Visible:Visibility.Collapsed;
        if(failed){
            B<TextBlock>("CockpitFailedStepText").Text="卡在："+(s.FailedStepShortLabel??"异常");
            B<TextBlock>("CockpitErrorSummary").Text=s.ErrorSummary??"";
            var hints=B<StackPanel>("CockpitHintsPanel");
            hints.Children.Clear();
            if(s.TroubleshootHints!=null){
                for(int i=0;i<s.TroubleshootHints.Length;i++){
                    var ht=new TextBlock {Text=s.TroubleshootHints[i],TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,i==0?0:3,0,0)};
                    ht.SetResourceReference(TextBlock.FontSizeProperty,"FontCaption");
                    ht.SetResourceReference(TextBlock.LineHeightProperty,"LineHeightCaption");
                    ht.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
                    hints.Children.Add(ht);
                }
            }
            if(!cockpitAutoExpandedFailure){
                cockpitAutoExpandedFailure=true;
                B<Expander>("CockpitLogExpander").IsExpanded=true;
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate {
                    if(!closing&&B<StackPanel>("SwitchCockpitPage").Visibility==Visibility.Visible)
                        B<Border>("CockpitTroubleshootCard").BringIntoView();
                }));
            }
        }

        var logs=s.SnapshotLogs();
        B<TextBox>("CockpitLogText").Text=logs.Length==0?"等待进程日志…":string.Join("\n",logs);
        B<ScrollViewer>("CockpitLogScroll").ScrollToBottom();

        var retryBtn=B<Button>("CockpitRetryButton");
        var doneBtn=B<Button>("CockpitDoneButton");
        var cancelBtn=B<Button>("CockpitCancelButton");
        retryBtn.Visibility=(s.State==SwitchRunState.Failed||s.State==SwitchRunState.Cancelled)&&s.RetryAction!=null?Visibility.Visible:Visibility.Collapsed;
        doneBtn.Visibility=s.State==SwitchRunState.Succeeded?Visibility.Visible:Visibility.Collapsed;
        cancelBtn.Visibility=s.State==SwitchRunState.Running?Visibility.Visible:Visibility.Collapsed;
        cancelBtn.IsEnabled=s.CanCancel&&!s.CommitLocked;
        cancelBtn.Content=s.CommitLocked?"正在写入配置…":"取消切换";
        B<Button>("CockpitCopyLogButton").Content=s.State==SwitchRunState.Failed?"复制排查日志":"复制日志";
        bool showRebind=failed&&s.OfferRebind;
        bool showRecover=failed&&s.OfferRecoverHistory;
        bool showMirror=failed&&s.OfferDownloadMirror;
        B<Button>("CockpitDownloadCodexButton").Visibility=showMirror?Visibility.Visible:Visibility.Collapsed;
        B<Button>("CockpitRebindButton").Visibility=showRebind?Visibility.Visible:Visibility.Collapsed;
        B<Button>("CockpitRecoverButton").Visibility=showRecover?Visibility.Visible:Visibility.Collapsed;
        B<WrapPanel>("CockpitRecoveryRow").Visibility=(showRebind||showRecover||showMirror)?Visibility.Visible:Visibility.Collapsed;
        bool showBackLink=s.State!=SwitchRunState.Succeeded;
        B<Button>("CockpitBackSettingsButton").Visibility=showBackLink?Visibility.Visible:Visibility.Collapsed;
        B<Button>("CockpitBackSettingsButton").Content=s.State==SwitchRunState.Running?"后台继续 · 返回设置":"返回设置";
        B<StackPanel>("CockpitSecondaryRow").Visibility=(showRebind||showRecover||showMirror||showBackLink)?Visibility.Visible:Visibility.Collapsed;
        B<Button>("ViewSwitchCockpit").Visibility=Visibility.Visible;
        B<Button>("ViewSwitchCockpit").Content=s.State==SwitchRunState.Running?"查看实时切换进程":s.State==SwitchRunState.Failed?"查看失败详情与排查指引":"查看切换进程日志";
        UpdateCodexInfoCardVisibility();
    }

    private void RenderCockpitSteps(SwitchSession s)
    {
        var list=B<StackPanel>("CockpitStepList");
        list.Children.Clear();
        var steps=s.SnapshotSteps();
        for(int i=0;i<steps.Length;i++){
            var step=steps[i];
            bool isLast=i==steps.Length-1;
            var rowWrap=new Border {CornerRadius=new CornerRadius(7),Padding=new Thickness(6,5,6,5),Margin=new Thickness(0,0,0,isLast?0:2)};
            if(step.State==SwitchStepState.Active)rowWrap.SetResourceReference(Border.BackgroundProperty,"CockpitActiveRowBg");
            else if(step.State==SwitchStepState.Failed)rowWrap.SetResourceReference(Border.BackgroundProperty,"DangerSurface");

            var grid=new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(24)});
            grid.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(1,GridUnitType.Star)});

            // Left timeline track + circular status node
            var rail=new Grid {HorizontalAlignment=HorizontalAlignment.Center,Width=20};
            if(!isLast){
                var line=new Border {Width=1.5,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Stretch,Margin=new Thickness(0,18,0,-9)};
                line.SetResourceReference(Border.BackgroundProperty,step.State==SwitchStepState.Done||step.State==SwitchStepState.Skipped?"Accent":"CockpitRailPending");
                line.Opacity=step.State==SwitchStepState.Done||step.State==SwitchStepState.Skipped?0.45:0.85;
                rail.Children.Add(line);
            }
            var node=new Border {Width=18,Height=18,CornerRadius=new CornerRadius(9),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,1,0,0)};
            if(step.State==SwitchStepState.Done){
                node.SetResourceReference(Border.BackgroundProperty,"Accent");
                var g=new TextBlock {Text="\uE73E",FontFamily=UiFonts.IconFamily,FontSize=9.5,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
                g.SetResourceReference(TextBlock.ForegroundProperty,"CheckInk");
                node.Child=g;
            }else if(step.State==SwitchStepState.Active){
                node.SetResourceReference(Border.BackgroundProperty,"TonalBg");
                node.SetResourceReference(Border.BorderBrushProperty,"Accent");
                node.BorderThickness=new Thickness(1.5);
                var dot=new System.Windows.Shapes.Ellipse {Width=6,Height=6,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
                dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"Accent");
                node.Child=dot;
            }else if(step.State==SwitchStepState.Failed){
                node.SetResourceReference(Border.BackgroundProperty,"Danger");
                var g=new TextBlock {Text="\uE711",FontFamily=UiFonts.IconFamily,FontSize=9,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
                g.SetResourceReference(TextBlock.ForegroundProperty,"PrimaryInk");
                node.Child=g;
            }else if(step.State==SwitchStepState.Cancelled){
                node.SetResourceReference(Border.BackgroundProperty,"WarnSurface");
                node.SetResourceReference(Border.BorderBrushProperty,"Warning");
                node.BorderThickness=new Thickness(1.2);
                var g=new TextBlock {Text="—",FontSize=9.5,FontWeight=FontWeights.Bold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
                g.SetResourceReference(TextBlock.ForegroundProperty,"Warning");
                node.Child=g;
            }else if(step.State==SwitchStepState.Skipped){
                node.SetResourceReference(Border.BackgroundProperty,"CockpitStepPendingBg");
                var g=new TextBlock {Text="—",FontSize=9.5,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
                g.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
                node.Child=g;
            }else{
                node.SetResourceReference(Border.BackgroundProperty,"CockpitStepPendingBg");
                var num=new TextBlock {Text=(i+1).ToString(),FontSize=9.5,FontWeight=FontWeights.SemiBold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
                num.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
                node.Child=num;
            }
            rail.Children.Add(node);
            grid.Children.Add(rail);

            var content=new StackPanel {Margin=new Thickness(6,0,0,0)};
            Grid.SetColumn(content,1);
            var head=new DockPanel {LastChildFill=true};
            string dur=step.DurationText;
            if(!string.IsNullOrEmpty(dur)){
                var durTxt=new TextBlock {Text=dur,Margin=new Thickness(8,0,0,0),VerticalAlignment=VerticalAlignment.Center};
                System.Windows.Documents.Typography.SetNumeralAlignment(durTxt,FontNumeralAlignment.Tabular);
                durTxt.SetResourceReference(TextBlock.FontSizeProperty,"FontMicro");
                durTxt.SetResourceReference(TextBlock.ForegroundProperty,
                    step.State==SwitchStepState.Failed?"DangerInk":
                    step.State==SwitchStepState.Active?"Accent":"Muted");
                DockPanel.SetDock(durTxt,Dock.Right);
                head.Children.Add(durTxt);
            }
            var titleTxt=new TextBlock {
                Text=step.Title,
                FontWeight=(step.State==SwitchStepState.Active||step.State==SwitchStepState.Failed)?FontWeights.SemiBold:FontWeights.Medium,
                TextTrimming=TextTrimming.CharacterEllipsis,
                VerticalAlignment=VerticalAlignment.Center
            };
            titleTxt.SetResourceReference(TextBlock.FontSizeProperty,"FontNote");
            titleTxt.SetResourceReference(TextBlock.ForegroundProperty,
                step.State==SwitchStepState.Pending?"Muted":
                step.State==SwitchStepState.Failed?"DangerInk":"Ink");
            head.Children.Add(titleTxt);
            content.Children.Add(head);

            if(!string.IsNullOrEmpty(step.Detail)&&(step.State==SwitchStepState.Active||step.State==SwitchStepState.Failed||step.State==SwitchStepState.Cancelled||step.State==SwitchStepState.Done||step.State==SwitchStepState.Skipped)){
                var det=new TextBlock {Text=step.Detail,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,0)};
                det.SetResourceReference(TextBlock.FontSizeProperty,"FontCaption");
                det.SetResourceReference(TextBlock.LineHeightProperty,"LineHeightCaption");
                det.SetResourceReference(TextBlock.ForegroundProperty,step.State==SwitchStepState.Failed?"DangerInk":"Muted");
                content.Children.Add(det);
            }
            grid.Children.Add(content);
            rowWrap.Child=grid;
            list.Children.Add(rowWrap);
        }
    }

    private async void CopyCockpitDiagnostics()
    {
        if(cockpitSession==null)return;
        var btn=B<Button>("CockpitCopyLogButton");
        string report=cockpitSession.BuildDiagnosticReport();
        bool copied=false;
        for(int attempt=0;attempt<2&&!copied;attempt++){
            bool retryWait=false;
            try{
                System.Windows.Clipboard.SetDataObject(report,true);
                copied=true;
            }catch(ExternalException){
                retryWait=attempt==0;
            }catch(SystemException){break;}
            if(retryWait)await Task.Delay(80);
        }
        if(closing||root==null)return;
        btn.Content=copied?"✓ 已复制日志":"剪贴板被占用，请重试";
        await Task.Delay(1800);
        if(!closing&&root!=null&&cockpitSession!=null)
            btn.Content=cockpitSession.State==SwitchRunState.Failed?"复制排查日志":"复制日志";
    }

    private void OpenCodexHomeFolder()
    {
        try{
            string home=CodexConnection.Home();
            if(!string.IsNullOrEmpty(home)&&Directory.Exists(home))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe",home){UseShellExecute=true});
        }catch(SystemException){ }
    }

    private void Settings(bool show)
    {
        StopSmoothScroll();
        CloseSwitchConfirm();
        if(show)SetTeamWelcome(false);
        bool pending=false;
        try {pending=Directory.Exists(Path.Combine(CodexConnection.Home(),"switchbox-history","pending"));}
        catch(SystemException) { }
        B<Button>("PendingHistoryLink").Visibility=pending?Visibility.Visible:Visibility.Collapsed;
        B<ScrollViewer>("PageScroll").ScrollToTop();
        B<StackPanel>("SwitchCockpitPage").Visibility=Visibility.Collapsed;
        B<Border>("CockpitDockedFooter").Visibility=Visibility.Collapsed;
        B<StackPanel>("HistoryPage").Visibility=Visibility.Collapsed;
        ClearKeyDraft();editingKey=false;B<StackPanel>("KeyPage").Visibility=Visibility.Collapsed;
        bool wasHome=B<StackPanel>("HomePage").Visibility==Visibility.Visible;
        bool wasSettings=B<StackPanel>("SettingsPage").Visibility==Visibility.Visible;
        B<StackPanel>("HomePage").Visibility=show?Visibility.Collapsed:Visibility.Visible;B<StackPanel>("SettingsPage").Visibility=show?Visibility.Visible:Visibility.Collapsed;
        if(show&&!wasSettings)AnimatePageIn(B<StackPanel>("SettingsPage"),true);
        else if(!show&&!wasHome)AnimatePageIn(B<StackPanel>("HomePage"),false);
        B<Button>("CodexHistoryButton").Visibility=show?Visibility.Collapsed:Visibility.Visible;
        B<Button>("BackButton").Visibility=show?Visibility.Visible:Visibility.Collapsed;B<Button>("SettingsButton").Visibility=show?Visibility.Collapsed:Visibility.Visible;SetHeadingText(show?"设置":sub2Mode?"Switchbox 额度":"Codex 额度",show);
        if(show){
            B<CheckBox>("ConfirmSwitchSetting").IsChecked=!ServiceEndpoint.SkipCodexSwitchConfirm;
            B<CheckBox>("UseSystemProxySetting").IsChecked=ServiceEndpoint.UseSystemProxy;
            if(RefreshOfficialAccountsRequested!=null)RefreshOfficialAccountsRequested();
            var a=MainAccount;noteAlias=a==null?null:a.alias;B<TextBox>("NoteInput").Text=a==null?"":AccountNames.Note(a.alias)??"";B<TextBlock>("RawAlias").Text=a==null?"尚无账号":AccountNames.Label(a);B<Button>("SaveNoteButton").IsEnabled=a!=null;SetSettingsNotice(sub2Mode?"":"备注仅保存在这台电脑。");
        }
    }
    private void SaveNote()
    {
        var a=data==null?null:data.accounts.FirstOrDefault(account=>account.alias==noteAlias);if(a==null)return;
        try {AccountNames.Save(a.alias,B<TextBox>("NoteInput").Text);SetSettingsNotice("备注已保存");Render();if(NotesChanged!=null)NotesChanged(this,EventArgs.Empty);}
        catch(IOException){SetSettingsNotice("备注未能保存，请稍后重试。");}
        catch(UnauthorizedAccessException){SetSettingsNotice("无法保存本地备注。");}
    }
    internal void WriteEvidence()
    {
        if(!IsVisible||DesktopMonitor.EvidenceDirectory==null)return;int backdrop;var handle=new WindowInteropHelper(this).Handle;int hr=DwmGetWindowAttribute(handle,38,out backdrop,4);
        var a=MainAccount;
        File.WriteAllText(Path.Combine(DesktopMonitor.EvidenceDirectory,"ui-state.json"),new JavaScriptSerializer().Serialize(new{title=Title,width=ActualWidth,height=ActualHeight,backdropHresult=hr,backdrop=backdrop,mainAccount=a==null?null:AccountNames.Label(a),otherAccountsExpanded=B<Expander>("OtherAccounts").IsExpanded,visible=IsVisible}));
    }
    internal void Shutdown(){if(closing)return;closing=true;if(cockpitTimer!=null)cockpitTimer.Stop();if(cockpitSession!=null)cockpitSession.Changed-=OnCockpitSessionChanged;StopSmoothScroll();Microsoft.Win32.SystemEvents.UserPreferenceChanged-=ThemeChanged;Microsoft.Win32.SystemEvents.DisplaySettingsChanged-=DisplayChanged;EndCodex(null,false);edgeDock.Dispose();Close();}
}
