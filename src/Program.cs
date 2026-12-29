using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class Program
{
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint processId);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr window,uint message,IntPtr wParam,IntPtr lParam,uint flags,uint timeout,out UIntPtr result);
    private static bool TellInstance(uint message,IntPtr value,long member=0)
    {
        IntPtr window=DesktopFacts.FindWindow(null,Brand.WindowTitle);
        if(window==IntPtr.Zero)return false;
        if(message==CodexSetupMessage||message==StartTeamSetupMessage) {
            uint pid;
            DesktopFacts.GetWindowThreadProcessId(window,out pid);
            if(pid!=0)AllowSetForegroundWindow(pid);
        }
        if(message!=StartTeamSetupMessage)return PostMessage(window,message,value,new IntPtr(member));
        UIntPtr result;
        return SendMessageTimeout(window,message,value,IntPtr.Zero,2,1500,out result)!=IntPtr.Zero&&result.ToUInt64()==1;
    }

    private static bool OlderAssistantRunning()
    {
        IntPtr window=DesktopFacts.FindWindow(null,Brand.WindowTitle);
        if(window==IntPtr.Zero)return false;
        uint pid;
        DesktopFacts.GetWindowThreadProcessId(window,out pid);
        try {
            using(var process=System.Diagnostics.Process.GetProcessById((int)pid)) {
                var version=process.MainModule.FileVersionInfo;
                return new Version(version.FileMajorPart,version.FileMinorPart,version.FileBuildPart,version.FilePrivatePart)
                    .CompareTo(typeof(Program).Assembly.GetName().Version)<0;
            }
        } catch(System.ComponentModel.Win32Exception) {return false;}
        catch(InvalidOperationException) {return false;}
        catch(ArgumentException) {return false;}
    }
    private static void WarnIfLegacyMemberRunning()
    {
#if SWITCHBOX_BRAND && !QUOTA_FIXTURE
        if(DesktopFacts.FindWindow(null,"CPAplusQuota.UIHost.20261019")==IntPtr.Zero)return;
        using(var legacy=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Brand.LegacySettingsPath)) {
            if(legacy!=null&&String.Equals(legacy.GetValue("QuotaSource") as string,"Sub2",StringComparison.Ordinal)) {
                MessageBox.Show("检测到旧版 CPAplus 仍在以团队成员模式运行，两进程共用登录凭据可能导致互踢下线。请先在托盘退出旧版助手。",Brand.Title);
            }
        }
#endif
    }
    internal static readonly uint ShowMessage = RegisterWindowMessage(Brand.Message("Show"));
    internal static readonly uint TaskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
    internal static readonly uint ExitMessage = RegisterWindowMessage(Brand.Message("Exit"));
    internal static readonly uint CodexSetupMessage = RegisterWindowMessage(Brand.Message("Sub2CodexSetup.Bound"));
    internal static readonly uint ConfigureCodexAddressMessage = RegisterWindowMessage(Brand.Message("ConfigureCodexAddress"));
    internal static readonly uint OpenDefaultCodexMessage = RegisterWindowMessage(Brand.Message("OpenDefaultCodex"));
    internal static readonly uint ModeMessage = RegisterWindowMessage(Brand.Message("Mode"));
    internal static readonly uint StartTeamSetupMessage = RegisterWindowMessage(Brand.Message("StartTeamSetup"));

    [STAThread]
    private static void Main(string[] args)
    {
        try {
            System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12 | (System.Net.SecurityProtocolType)12288;
        } catch (NotSupportedException) {
            try { System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12; }
            catch (NotSupportedException) { }
        }
        try {
            System.Net.ServicePointManager.DefaultConnectionLimit = 16;
            System.Net.ServicePointManager.Expect100Continue = false;
        } catch (NotSupportedException) { }
        if(args.Length==2&&args[0]=="--codex-provider-credential") {
            try {
                string value=CredentialStore.Load(CodexDefaultProfile.CredentialTarget(args[1]));
                if(String.IsNullOrWhiteSpace(value)) {Environment.ExitCode=1;return;}
                byte[] bytes=System.Text.Encoding.UTF8.GetBytes(value);
                try {using(var output=Console.OpenStandardOutput())output.Write(bytes,0,bytes.Length);}
                finally {Array.Clear(bytes,0,bytes.Length);}
            } catch(SystemException) {Environment.ExitCode=1;}
            return;
        }
        int wrappedExit;
        if(CodexDesktop.TryRunDesktopCli(args,out wrappedExit)) { Environment.ExitCode=wrappedExit; return; }
        bool handoff=args.Contains("--update-ready");
        if(!handoff)AppSelfUpdater.HandleStartupArgs(args, Application.ExecutablePath);
        SetCurrentProcessExplicitAppUserModelID(Brand.Scope+".UI.20261019");
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        int codexKeyId=0; long member=0;
        bool configureCodexAddress=false;
        if(args.Length>0&&args[0]=="--sub2-codex") {
            if(Brand.CpaOnly){Environment.ExitCode=2;return;}
            LegacySettings.Import();
            string configuredOrigin=ServiceEndpoint.Sub2Server;
            configureCodexAddress=args.Length==2 && configuredOrigin==null && CodexConnection.IsBoundLink(args[1]);
            if(!configureCodexAddress && (args.Length!=2 || !CodexConnection.ParseBoundRequest(args[1],configuredOrigin,out codexKeyId,out member))) {
#if !QUOTA_FIXTURE
                MessageBox.Show("网页与助手的服务地址不一致，或链接已过期。请从对应团队的新版成员页重新配置。","Switchbox Codex");
#endif
                Environment.ExitCode=2;return;
            }
        }
        if(args.Length==1&&args[0]=="--migrate-startup"){Environment.ExitCode=StartupRegistration.Migrate()?0:2;return;}
        if(args.Length==1&&args[0]=="--restore-startup"){Environment.ExitCode=StartupRegistration.RestoreLegacy()?0:2;return;}
        if(args.Contains("--enable-startup")||args.Contains("--disable-startup")){
            StartupRegistration.SetEnabled(args.Contains("--enable-startup"));return;
        }
        if(args.Contains("--show")){Environment.ExitCode=TellInstance(ShowMessage,IntPtr.Zero)?0:2;return;}
        if(args.Any(a=>a.StartsWith("--mode="))) { string mode=args.First(a=>a.StartsWith("--mode=")).Substring(7); int value=(int)(VisibilityMode)Enum.Parse(typeof(VisibilityMode),mode);Environment.ExitCode=TellInstance(ModeMessage,new IntPtr(value+1))?0:2;return; }
        if (args.Contains("--exit")) { Environment.ExitCode=TellInstance(ExitMessage,IntPtr.Zero)?0:2;return; }
        bool openCodex=args.Length==1&&args[0]=="--open-codex";
        bool afterUpdate=args.Contains("--after-update");
        bool startTeamSetup=!afterUpdate&&args.Length==0&&ServiceEndpoint.HostedOrigin!=null;
        bool created;
        using (var ready=AppSelfUpdater.OpenReadyEvent(args))
        using (var singleton = new Mutex(true, Brand.MutexName, out created))
        {
            if(handoff && ready==null)return;
            if (!created && ready==null) {
                if(codexKeyId>0) Environment.ExitCode=TellInstance(CodexSetupMessage,new IntPtr(codexKeyId),member)?0:2;
                else if(configureCodexAddress) Environment.ExitCode=TellInstance(ConfigureCodexAddressMessage,IntPtr.Zero)?0:2;
                else if(openCodex) Environment.ExitCode=TellInstance(OpenDefaultCodexMessage,IntPtr.Zero)?0:2;
                else if(!args.Contains("--background")&&OlderAssistantRunning()) {
                    MessageBox.Show("请先在托盘退出正在运行的旧版额度助手，再运行刚下载的新版本。",Brand.Title);
                }
                else if(startTeamSetup) {
                    if(!TellInstance(StartTeamSetupMessage,IntPtr.Zero))
                        MessageBox.Show("请先在托盘退出正在运行的额度助手，再运行刚下载的版本。",Brand.Title);
                }
                else if(!args.Contains("--background"))TellInstance(ShowMessage,IntPtr.Zero);
                return;
            }
            if(afterUpdate && ready==null && AppSelfUpdater.NormalizeUpdatedName(Application.ExecutablePath))return;
            LegacySettings.Import();
            if(!args.Contains("--background"))WarnIfLegacyMemberRunning();
            bool showInitial=afterUpdate||args.Contains("--preview")||(!args.Contains("--background")&&!startTeamSetup&&!openCodex&&codexKeyId<=0&&!configureCodexAddress&&String.IsNullOrEmpty(ServiceEndpoint.Current)&&ServiceEndpoint.Sub2Server==null);
            Action updateReady=null;
            if(ready!=null) updateReady=delegate {
                ready.Set();
                ready.Dispose();
                Task.Run(()=>AppSelfUpdater.HandleStartupArgs(args,Application.ExecutablePath));
            };
            using (var context = new TrayContext(showInitial,codexKeyId,member,openCodex,configureCodexAddress,startTeamSetup,updateReady)) Application.Run(context);
        }
    }

    internal static Icon CreateIcon()
    {
        using (var stream = typeof(Program).Assembly.GetManifestResourceStream("QuotaIcon.ico"))
        using (var icon = new Icon(stream, SystemInformation.SmallIconSize))
        {
            return (Icon)icon.Clone();
        }
    }
}

internal sealed class TrayContext : ApplicationContext
{
    private readonly QuotaForm form;
    private readonly NotifyIcon tray;
    private readonly TrayMenu menu;
    private readonly Icon icon;
    private readonly TaskbarStrip strip;
    private readonly DesktopMonitor desktop;
    private QuotaApi api = new QuotaApi();
    private Sub2QuotaApi sub2;
    private Sub2QuotaApi draftSub2;
    private bool useSub2;
    private bool sub2Connected;
    private bool sub2Rejected;
    private bool sub2SigningOut;
    private bool HasConnection { get { return useSub2 ? sub2Connected : key != null; } }
    private CodexRunMode currentCodexMode = CodexRunMode.Stopped;
    private DateTimeOffset lastUpdateCheckAt = DateTimeOffset.MinValue;
    private bool checkingUpdate;
    private string availableUpdateVersion;
    private CpaPublicRelease availableCpaRelease;
    private string updateStatusMessage;
    private string lastSelectionMode;
    private string lastSelectionAlias;
    private static string TruncateTray(string text) { return text.Length <= 63 ? text : text.Substring(0, 63); }
    private string ModeTraySuffix()
    {
        if (currentCodexMode == CodexRunMode.Team) return useSub2 ? " · 团队 Codex" : " · CPA Codex";
        if (currentCodexMode == CodexRunMode.Official) return " · 个人 Codex";
        return "";
    }
    private void SyncCodexRunMode()
    {
        var mode = CodexDefaultProfile.ReadCurrentMode(desktop.CodexRunning, CodexConnection.Home());
        currentCodexMode = mode;
        form.SetCodexRunMode(mode);
        strip.SetCodexRunMode(mode);
    }
    private void RefreshOfficialAccounts()
    {
        try {
            var slots = CodexDefaultProfile.ListOfficialAccounts(CodexConnection.Home());
            form.SetOfficialAccounts(slots);
        } catch (SystemException) { }
    }
    private void RemoveOfficialAccount(string slotId)
    {
        if (exiting || codexBusy || String.IsNullOrEmpty(slotId)) return;
        try {
            if (CodexDefaultProfile.RemoveOfficialAccount(CodexConnection.Home(), slotId)) {
                RefreshOfficialAccounts();
                form.SetCodexStatus("已移除保存的官方账号登录态。");
            }
        } catch (SystemException) {
            form.SetCodexStatus("无法移除该官方账号登录态。", true);
        }
    }
    private static void OpenExternalUrl(string url)
    {
        try {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) ||
                !String.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        } catch (ArgumentException) { }
        catch (System.ComponentModel.Win32Exception) { }
        catch (InvalidOperationException) { }
    }
    private void OpenOriginPage(string relativePath)
    {
        if (!useSub2) {
            OpenExternalUrl(CpaPublicUpdater.ReleasesWebUrl);
            return;
        }
        try {
            string candidate = sub2 != null ? sub2.Origin : (ServiceEndpoint.Sub2Server ?? ServiceEndpoint.HostedOrigin);
            if (string.IsNullOrEmpty(candidate)) return;
            string origin = ServiceEndpoint.Normalize(candidate);
            string url = origin + relativePath;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        } catch (ArgumentException) { }
        catch (System.ComponentModel.Win32Exception) { }
        catch (InvalidOperationException) { }
    }
    private bool updatingApp,installingApp;
    private int? updateProgressPercent;
    private async Task InstallUpdateAsync()
    {
        if (exiting || updatingApp || checkingUpdate) return;
        if (codexBusy) {
            form.SetUpdateState(availableUpdateVersion,false,"请等待 Codex 操作完成后再更新。");
            return;
        }
        bool publicCpa = !useSub2;
        if (!publicCpa && (sub2 == null || !sub2Connected)) {
            updateStatusMessage = "请先登录团队账号后再更新";
            form.SetUpdateState(availableUpdateVersion, false, updateStatusMessage);
            return;
        }
        string targetVersion = availableUpdateVersion;
        if (String.IsNullOrEmpty(targetVersion) || (publicCpa && availableCpaRelease == null)) {
            await CheckForUpdatesAsync(true);
            targetVersion = availableUpdateVersion;
            if (String.IsNullOrEmpty(targetVersion) || (publicCpa && availableCpaRelease == null)) return;
        }
        string exe = Application.ExecutablePath;
        try {
            AppSelfUpdater.ValidateTargetDirectoryWritable(exe);
        } catch (SystemException) {
            updateStatusMessage = "当前目录无写入权限，已打开网页下载新版";
            form.SetUpdateState(targetVersion, false, updateStatusMessage);
            if (publicCpa) OpenExternalUrl(CpaPublicUpdater.ReleasesWebUrl);
            else OpenOriginPage("/dashboard");
            return;
        }
        string dir = Path.GetDirectoryName(Path.GetFullPath(exe));
        string staged = Path.Combine(dir, "." + Path.GetFileName(exe) + ".update-" + Guid.NewGuid().ToString("N") + ".tmp");
        updatingApp = true;
        updateProgressPercent = 0;
        updateStatusMessage = "正在下载 v" + targetVersion + "…";
        form.SetUpdateState(targetVersion, false, updateStatusMessage, true, 0);
        var client = sub2;
        var cpaRelease = availableCpaRelease;
        try {
            bool retrying=false;
            Action<int> reportProgress = delegate(int pct) {
                if (exiting || form.IsDisposed) return;
                try {
                    form.BeginInvoke(new Action(delegate {
                        if (exiting || !updatingApp || updateProgressPercent==null) return;
                        updateProgressPercent = pct;
                        updateStatusMessage = (retrying?"正在重试下载（2/2）v":"正在下载 v") + targetVersion + "…";
                        form.SetUpdateState(targetVersion, false, updateStatusMessage, true, pct);
                    }));
                } catch (InvalidOperationException) { }
            };
            string actualVersion;
            if (publicCpa) {
                await CpaPublicUpdater.DownloadReleaseAsync(cpaRelease, staged, reportProgress, CancellationToken.None, retrying:delegate {
                    if (exiting || form.IsDisposed) return;
                    retrying=true;
                    updateProgressPercent=0;
                    updateStatusMessage="下载中断，正在自动重试（2/2）…";
                    form.SetUpdateState(targetVersion,false,updateStatusMessage,true);
                });
                actualVersion = cpaRelease.Version;
            } else {
                actualVersion = await client.DownloadLatestWindowsAsync(staged, targetVersion, reportProgress, CancellationToken.None);
            }
            if (exiting || (!publicCpa && sub2 != client)) return;
            updateProgressPercent = null;
            updateStatusMessage = "正在校验新版本…";
            form.SetUpdateState(actualVersion ?? targetVersion, false, updateStatusMessage, true, null);
            string expectedProduct = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).ProductName;
            AppSelfUpdater.ValidateDownloadedExecutable(staged, actualVersion ?? targetVersion, expectedProduct);
            if (codexBusy) throw new InvalidOperationException("请等待 Codex 操作完成后再更新。");
            updateStatusMessage = Brand.CpaOnly ? "正在启动新版，等待窗口显示…" : "正在安装更新并重启…";
            form.SetUpdateState(actualVersion ?? targetVersion, false, updateStatusMessage, true, null);
            if (Brand.CpaOnly) {
                installingApp=true;
                codexBusy=true;
                form.SetCodexBusy(true);
                await Task.Run(()=>AppSelfUpdater.InstallAndConfirm(exe,staged));
                installingApp=false;
            } else AppSelfUpdater.ApplyInPlaceAndRelaunch(exe, staged, System.Diagnostics.Process.GetCurrentProcess().Id, true);
            exiting = true;
            ExitThread();
        } catch (QuotaAuthException) {
            updateStatusMessage = "登录已失效，请重新登录后再更新";
        } catch (System.Net.Http.HttpRequestException) {
            updateStatusMessage = "更新包下载失败，请检查网络后再点「立即更新」。";
        } catch (OperationCanceledException) {
            updateStatusMessage = "更新包下载超时，请再点「立即更新」重试。";
        } catch (SystemException ex) {
            updateStatusMessage = "更新失败：" + ex.Message;
        } finally {
            try { File.Delete(staged); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            if (installingApp) {
                installingApp=false;
                codexBusy=false;
                if(!form.IsDisposed) form.SetCodexBusy(false);
            }
            updatingApp = false;
            updateProgressPercent = null;
            if (!exiting && !form.IsDisposed && (publicCpa || sub2 == client))
                form.SetUpdateState(availableUpdateVersion, false, updateStatusMessage);
        }
    }
    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (exiting || checkingUpdate) return;
#if QUOTA_FIXTURE
        if (!manual) return;
#endif
        bool publicCpa = !useSub2;
        if (!publicCpa && (sub2 == null || !sub2Connected)) {
            if (manual) {
                updateStatusMessage = "请先登录团队账号后再检查更新";
                form.SetUpdateState(null, false, updateStatusMessage);
            }
            return;
        }
        if (!manual && (DateTimeOffset.UtcNow - lastUpdateCheckAt) < TimeSpan.FromHours(6)) return;
        lastUpdateCheckAt = DateTimeOffset.UtcNow;
        checkingUpdate = true;
        if (manual) {
            updateStatusMessage = "正在检查更新…";
            form.SetUpdateState(availableUpdateVersion, true, updateStatusMessage);
        }
        var client = sub2;
        try {
            if (publicCpa) {
                var release = await CpaPublicUpdater.FetchLatestWindowsReleaseAsync(CancellationToken.None);
                if (exiting || useSub2) return;
                if (release != null && CpaPublicUpdater.IsNewerVersion(release.Version, UiFonts.AppVersion)) {
                    availableCpaRelease = release;
                    availableUpdateVersion = release.Version;
                    updateStatusMessage = "发现新版本 v" + release.Version + "，点击立即更新并重启";
                } else {
                    availableCpaRelease = null;
                    availableUpdateVersion = null;
                    updateStatusMessage = manual ? ("已是最新版本（v" + UiFonts.AppVersion + "）") : null;
                }
            } else {
                string latest = await client.LatestWindowsVersionAsync(CancellationToken.None);
                if (exiting || sub2 != client || !sub2Connected) return;
                if (!string.IsNullOrEmpty(latest) && Sub2QuotaApi.IsNewerVersion(latest, UiFonts.AppVersion)) {
                    availableCpaRelease = null;
                    availableUpdateVersion = latest;
                    updateStatusMessage = "发现新版本 v" + latest + "，点击立即更新并重启";
                } else {
                    availableCpaRelease = null;
                    availableUpdateVersion = null;
                    updateStatusMessage = manual ? ("已是最新版本（v" + UiFonts.AppVersion + "）") : null;
                }
            }
        } catch (QuotaAuthException) {
            if (manual) updateStatusMessage = "登录已失效，请重新登录后再检查更新";
        } catch (System.Net.Http.HttpRequestException) {
            if (manual) updateStatusMessage = "暂时无法检查更新，请检查网络或代理设置";
        } catch (OperationCanceledException) {
            if (manual) updateStatusMessage = "检查更新超时";
        } catch (SystemException) {
            if (manual) updateStatusMessage = "暂时无法检查更新";
        } finally {
            checkingUpdate = false;
            if (!exiting && (publicCpa || sub2 == client))
                form.SetUpdateState(availableUpdateVersion, false, updateStatusMessage);
        }
    }
    private string SourceLabel { get { return Brand.QuotaTitle; } }
    private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 15000 };
    private TrayMenuItem pinMenu;
    private CancellationTokenSource request;
    private bool readingCache;
    private int generation;
    private string key;
    private bool exiting;
    private bool active,activityInitialized;
    private long readAttempts;
    internal bool Active {get{return active;}}
    internal bool ReadTimerEnabled {get{return timer.Enabled;}}
    internal long ReadAttempts {get{return readAttempts;}}
    internal bool PopupInitialized {get{return form.PopupInitialized;}}

    internal TrayContext(bool show,int codexKeyId=0,long member=0,bool openCodex=false,bool configureCodexAddress=false,bool startTeamSetup=false,Action updateReady=null)
    {
        icon = Program.CreateIcon();
        form = new QuotaForm { Icon = icon };
        var handle = form.Handle;
        menu = new TrayMenu();
        strip = new TaskbarStrip();
        desktop = new DesktopMonitor(strip);
        form.TaskbarCreated += desktop.OnTaskbarCreated;
        desktop.TaskbarStatusChanged += form.SetTaskbarStatus;
        form.SetTaskbarStatus(desktop.TaskbarStatus);
        strip.AccountSelected += delegate(string alias){form.SetPrimaryAlias(alias);};
        form.AccountSelected += delegate(string alias){strip.SelectAccount(alias);};
        form.PreferAccountRequested += async delegate(string alias){await SelectPreference(alias);};
        form.NotesChanged += delegate {strip.RefreshNames();};
        form.ExitRequested += delegate { ExitThread(); };
        strip.DetailsRequested += delegate { form.TogglePopup(); };
        strip.ContextMenuRequested += delegate(Point pt) { menu.ShowAt(pt); };
        form.PopupVisibilityChanged += delegate(bool visible) { strip.SetPopupOpen(visible); };
        var modes = TrayMenuItem.Submenu("显示时机", "\uE7F4");
        var labels = new[] { "Codex 图形应用运行时", "仅 Codex 在前台", "始终显示", "Codex 未最小化时显示", "隐藏任务栏额度" };
        Action<int> selectMode=delegate(int value){
            if(value<0||value>=labels.Length)return;
            try {desktop.Mode=(VisibilityMode)value;}
            catch(UnauthorizedAccessException){form.SetStatus("显示方式未能保存。",true);return;}
            catch(System.Security.SecurityException){form.SetStatus("Windows 不允许保存显示方式。",true);return;}
            form.SetDisplayMode(value);for(int i=0;i<modes.Children.Count;i++)modes.Children[i].Checked=i==value;
            UpdateActivity();desktop.Reconcile();
        };
        for (int i=0;i<labels.Length;i++) {
            int choice=i;
            modes.Children.Add(TrayMenuItem.Toggle(labels[i], i==(int)desktop.Mode, delegate {selectMode(choice);}));
        }
        form.ModeRequested += selectMode;
        var startupMenu=TrayMenuItem.Toggle("随 Windows 静默启动", StartupRegistration.Enabled, delegate {SetStartup(!StartupRegistration.Enabled);});
        pinMenu=TrayMenuItem.Toggle("置顶悬浮", false, delegate {pinMenu.Checked=!pinMenu.Checked;form.SetPinned(pinMenu.Checked);});
        menu.Opening+=delegate {startupMenu.Checked=StartupRegistration.Enabled;};
        menu.Items.Add(TrayMenuItem.Action("查看额度", "\uE9D9", delegate { form.ShowPopup(); }));
        menu.Items.Add(TrayMenuItem.Action("刷新", "\uE72C", async delegate { form.ShowPopup();await Refresh(true); }));
        menu.Items.Add(TrayMenuItem.Action("服务地址…", "\uE774", delegate { Configure(); }));
        var codexMenu=TrayMenuItem.Submenu(Brand.Name+" Codex", "\uE756");
        codexMenu.Children.Add(TrayMenuItem.Action("Codex 设置…", "\uE713", delegate {form.ShowSettings();}));
        codexMenu.Children.Add(TrayMenuItem.Action("打开默认 Codex", "\uE8A7", delegate {
            bool isTeam=ReadDefaultCodex();
            string proxyMode=useSub2?"团队 Switchbox":"CPA 代理";
            form.RequestConfirmedSwitch("确认按默认配置打开 Codex",isTeam?"将以"+proxyMode+"模式启动":"将以官方 ChatGPT 模式启动",
                new[]{"如 Codex 正在运行，将先请求其正常退出","自动切换至已设定的默认模式并启动窗口","可在进程面板实时查看步骤与排查信息"},
                async delegate {await OpenDefaultCodex();});
        }));
        codexMenu.Children.Add(TrayMenuItem.Action("聊天记录…", "\uE81C", delegate {form.ShowHistory();}));
        menu.Items.Add(codexMenu);
        form.CodexSetupRequested+=async delegate(int id,long owner){await ConnectCodex(id,expectedMember:owner); };
        form.ConfigureCodexAddressRequested+=ConfigureCodexAddress;
        form.StartTeamSetupRequested+=StartTeamSetup;
        form.OpenDefaultCodexRequested+=async delegate {await OpenDefaultCodex();};
        form.DefaultCodexChanged+=SaveDefaultCodex;
        form.EnableBrowserConnectionRequested+=delegate {EnableBrowserConnection();};
        form.PersonalCodexRequested+=delegate {OpenPersonalCodex(true);};
        form.OfficialAccountSwitchRequested+=delegate(string slotId) {OpenPersonalCodex(true,false,slotId,false);};
        form.AddOfficialAccountRequested+=delegate {OpenPersonalCodex(true,false,null,true);};
        form.RemoveOfficialAccountRequested+=delegate(string slotId) {RemoveOfficialAccount(slotId);};
        form.RefreshOfficialAccountsRequested+=delegate {RefreshOfficialAccounts();};
        form.OfficialDeviceLoginRequested+=delegate {OpenPersonalCodex(true,true);};
        form.Sub2CodexRequested+=async delegate {await ConnectCodex(0,CodexAction.ResumeWindow);};
        form.CodexHistoryRequested+=async delegate {await ConnectCodex(0,CodexAction.CopyHistory);};
        form.OpenLegacyHistoryRequested+=async delegate {await ConnectCodex(0,CodexAction.PreviousTeamWindow);};
        form.OpenIndependentChatRequested+=async delegate {await ConnectCodex(0,CodexAction.NewChat);};
        form.OpenTeamCliRequested+=async delegate {await ConnectCodex(0,CodexAction.Cli);};
        form.RebindDeviceRequested+=async delegate {await ConnectCodex(0,CodexAction.ResumeWindow,rebind:true);};
        form.RecoverHistoryRequested+=async delegate {
            if(Brand.MemberOnly&&!CodexConnection.HasPendingHistory(CodexConnection.Home())&&
                CodexConnection.HasPendingHistory(CodexConnection.PersonalHome())){
                form.ShowSwitchConfirm("恢复旧版 Codex 切换？","旧版恢复会将未完成的切换回退到其备份设置。",
                    new[]{"先关闭正在使用该历史目录的 Codex","只处理旧版留下的待恢复记录"},
                    async delegate {await RecoverLocalHistory(CodexConnection.PersonalHome());});
            } else await RecoverLocalHistory(CodexConnection.Home());
        };
        form.CancelCodexRequested+=delegate {
            if(codexCancellation==null||codexCommitting)return;
            codexCancellation.Cancel();
            form.SetCodexCancelable(false);
            form.SetCodexStatus("正在取消切换…");
            if(activeCockpit!=null){
                activeCockpit.SetCancelable(false,false);
                activeCockpit.AppendStatus("取消","已请求停止切换，正在等待当前操作安全返回…");
            }
        };
        form.CheckUpdateRequested+=async delegate {await CheckForUpdatesAsync(true);};
        form.InstallUpdateRequested+=async delegate {await InstallUpdateAsync();};
        form.OpenDownloadPageRequested+=delegate {OpenOriginPage("/dashboard");};
        form.ProxySettingChanged+=delegate {
            CodexConnection.ResetSharedTransport();
            var oldApi=api;api=new QuotaApi();oldApi.Dispose();
            if(sub2!=null)sub2.InvalidateTransport();
            if(draftSub2!=null)draftSub2.InvalidateTransport();
        };
        var signOut = TrayMenuItem.Action("退出 Switchbox 登录", "\uF3B1", async delegate { await SignOutSub2(); });
        menu.Opening += delegate { signOut.Visible = useSub2; };
        menu.Items.Add(signOut);
        menu.Items.Add(TrayMenuItem.Separator());
        menu.Items.Add(modes);
        menu.Items.Add(pinMenu);
        menu.Items.Add(startupMenu);
        menu.Items.Add(TrayMenuItem.Separator());
        menu.Items.Add(TrayMenuItem.Action("退出", "\uE7E8", delegate { ExitThread(); }, danger:true));
        tray = new NotifyIcon { Icon = icon, Text = Brand.QuotaTitle, Visible = true };
        tray.MouseUp += delegate(object sender, MouseEventArgs e) {
            if (e.Button == MouseButtons.Left) form.TogglePopup();
            else if (e.Button == MouseButtons.Right) menu.ShowAt(System.Windows.Forms.Cursor.Position);
        };
        form.RefreshRequested += async delegate { await Refresh(true); };
        form.ConfigureRequested += delegate { Configure(); };
        form.KeySaveRequested += SaveKey;
        form.ReuseSub2Session = HasSub2Session;
        form.AuthenticateSub2 = AuthenticateSub2;
        form.StartupRequested += SetStartup;
        form.PinRequested += delegate { pinMenu.Checked = !pinMenu.Checked; form.SetPinned(pinMenu.Checked); };
        timer.Tick += async delegate { await Refresh(); };
        try { key = string.IsNullOrEmpty(QuotaApi.BaseUrl)?null:CredentialStore.Load(CredentialStore.Target); }
        catch (System.ComponentModel.Win32Exception) { form.SetStatus("无法读取 Windows 凭据，请重新配置密钥。", true); }
        if (!QuotaApi.IsValidKey(key)) key = null;
        try {
            string origin=ServiceEndpoint.Sub2Server;
            useSub2=ServiceEndpoint.UseSub2&&origin!=null;
            if (useSub2) sub2=new Sub2QuotaApi(origin);
            LoadSub2Connection();
        }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
        form.PopupCreated+=delegate {
            form.SetSource(useSub2?sub2.Origin:null,sub2Connected,key);form.SetDisplayMode((int)desktop.Mode);form.SetPinned(pinMenu.Checked);form.SetBusy(request!=null&&!readingCache);form.SetStartup(StartupRegistration.Enabled);
            if(strip.CurrentData!=null)form.ShowAccounts(strip.CurrentData,strip.SelectedAlias);
            form.SetPaused(!active);
            form.SetDefaultCodex(ReadDefaultCodex());
            form.SetCodexRunMode(currentCodexMode);
            form.SetUpdateState(availableUpdateVersion,checkingUpdate,updateStatusMessage,updatingApp,updateProgressPercent);
            RefreshOfficialAccounts();
        };
        desktop.CodexRunningChanged+=delegate {SyncCodexRunMode();RefreshOfficialAccounts();UpdateActivity();};
        if(!useSub2){var _=CheckForUpdatesAsync(false);}
        if(Brand.CpaOnly)form.BeginInvoke(new Action(()=>SyncCpaCatalog(true)));
        SyncCodexRunMode();
        UpdateActivity();
        if(sub2Connected) RegisterBrowserConnection(false);
        if (show) form.ShowPopup(updateReady);
        if(codexKeyId>0)form.BeginInvoke(new Action(async delegate {await ConnectCodex(codexKeyId,expectedMember:member);}));
        else if(configureCodexAddress)form.BeginInvoke(new Action(ConfigureCodexAddress));
        else if(openCodex)form.BeginInvoke(new Action(async delegate {await OpenDefaultCodex();}));
        else if(startTeamSetup)form.BeginInvoke(new Action(StartTeamSetup));
        if (!HasConnection) form.SetStatus(Brand.MemberOnly||useSub2?"请连接 Switchbox 成员账号。":"请在设置中配置服务地址并连接密钥。", false);
    }

    private void UpdateActivity(){SyncCodexRunMode();SetActive(useSub2||desktop.CodexRunning||desktop.Mode==VisibilityMode.Always);}
    private bool activityConnected;
    internal void SetActive(bool value)
    {
        bool connected=HasConnection;
        if(activityInitialized&&active==value&&activityConnected==connected)return;
        activityConnected=connected;
        activityInitialized=true;active=value;generation++;timer.Stop();
        timer.Interval = useSub2 ? 60000 : 15000;
        var previous=request;request=null;if(previous!=null)previous.Cancel();
        form.SetBusy(false);form.ClearAccounts();strip.UpdateData(null,!connected?"请登录":value?"正在查询额度…":"等待 Codex");
        if(!value){strip.Hide();form.SuspendPopup();tray.Text=Brand.QuotaTitle+" · 等待 Codex";}
        else {form.SetPaused(false);if(connected){timer.Start();var read=Refresh();}else{tray.Text=Brand.QuotaTitle+" · 请登录";}}
        WriteActivityEvidence();
    }
    private void SetStartup(bool enabled)
    {
        try {StartupRegistration.SetEnabled(enabled);form.SetStartup(StartupRegistration.Enabled);}
        catch(System.UnauthorizedAccessException){form.SetStartup(StartupRegistration.Enabled);form.SetStatus("无法修改开机启动项。",true);form.ShowPopup();}
        catch(System.Security.SecurityException){form.SetStatus("Windows 不允许修改启动项。",true);form.ShowPopup();}
    }
    private void WriteActivityEvidence()
    {
        if(DesktopMonitor.EvidenceDirectory==null)return;
        var json=new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new{time=DateTimeOffset.Now.ToString("o"),pid=System.Diagnostics.Process.GetCurrentProcess().Id,active=active,polling=timer.Enabled,readAttempts=readAttempts,popupCreated=form.PopupInitialized});
        System.IO.File.WriteAllText(System.IO.Path.Combine(DesktopMonitor.EvidenceDirectory,"resident-state.json"),json);
        System.IO.File.AppendAllText(System.IO.Path.Combine(DesktopMonitor.EvidenceDirectory,"resident-transitions.jsonl"),json+Environment.NewLine);
    }

    private void LoadSub2Connection()
    {
        try { sub2Connected = useSub2 && !sub2Rejected && sub2.HasSession(); }
        catch (System.ComponentModel.Win32Exception) {
            sub2Connected = false;
            form.SetStatus("Windows 无法读取 Switchbox 登录。", true);
        }
    }

    private void ResetSource()
    {
        activityInitialized = false;
        availableUpdateVersion = null;
        availableCpaRelease = null;
        updateStatusMessage = null;
        lastUpdateCheckAt = DateTimeOffset.MinValue;
        lastSelectionMode = null;
        lastSelectionAlias = null;
        form.KeySaved();
        form.SetSource(useSub2?sub2.Origin:null,sub2Connected,key);
        form.SetUpdateState(null,false,null);
        tray.Text = TruncateTray(SourceLabel+ModeTraySuffix());
        UpdateActivity();
        if (!HasConnection) form.SetStatus(Brand.MemberOnly||useSub2?"请连接 Switchbox 成员账号。":"请连接 CPA 密钥。", false);
    }

    private static bool ReadDefaultCodex()
    {
        try { return ServiceEndpoint.DefaultCodexIsTeam; }
        catch(UnauthorizedAccessException) { return false; }
        catch(System.Security.SecurityException) { return false; }
    }

    private void SaveDefaultCodex(bool team)
    {
        try {
            ServiceEndpoint.DefaultCodexIsTeam=team;
            form.SetDefaultCodex(team);
            form.SetReadFeedback(team?(useSub2?"已将团队 Switchbox 设为助手启动入口的默认配置。":"已将 CPA 代理设为助手启动入口的默认配置。"):"已将个人 Codex 设为助手启动入口的默认配置。");
        } catch(UnauthorizedAccessException) {
            form.SetStatus("Windows 未能保存默认配置。",true);
        } catch(System.Security.SecurityException) {
            form.SetStatus("Windows 未能保存默认配置。",true);
        }
    }

    private async Task OpenDefaultCodex()
    {
        if(ReadDefaultCodex()) await ConnectCodex(0,CodexAction.ResumeWindow);
        else OpenPersonalCodex(true);
    }

    private void EnableBrowserConnection()
    {
        form.ShowPopup();
        RegisterBrowserConnection(true);
    }

    private void RegisterBrowserConnection(bool showConfirmation)
    {
        try {
            CodexConnection.Register(Application.ExecutablePath);
            if(showConfirmation)form.SetReadFeedback("已启用网页连接。回到 Switchbox，点击「打开额度助手」。");
        } catch(UnauthorizedAccessException) {
            form.SetStatus("Windows 不允许启用网页连接。可从托盘打开团队 Codex，或使用网页手动配置。",true);
        } catch(System.Security.SecurityException) {
            form.SetStatus("Windows 不允许启用网页连接。可从托盘打开团队 Codex，或使用网页手动配置。",true);
        } catch(System.IO.IOException) {
            form.SetStatus("无法启用网页连接。可从托盘打开团队 Codex，或使用网页手动配置。",true);
        }
    }

    private void ConfigureCodexAddress()
    {
        Configure("请先填写团队网页提供的 HTTPS 服务地址并登录，再回网页点「打开额度助手」。");
    }

    private void StartTeamSetup()
    {
        string saved=ServiceEndpoint.Sub2Server;
        if(Brand.MemberOnly&&saved!=null&&!sub2Connected) {form.ShowKeyEditor(null,teamOrigin:saved);return;}
        if(ServiceEndpoint.HostedOrigin==null||sub2Connected||
           saved!=null&&saved!=ServiceEndpoint.HostedOrigin||!useSub2&&key!=null) {
            form.ShowPopup();
            return;
        }
        form.ShowKeyEditor(null,teamOrigin:ServiceEndpoint.HostedOrigin);
    }

    private void Configure(string signInNotice=null)
    {
        if (!sub2SigningOut && !exiting) form.ShowKeyEditor(useSub2 ? null : key,signInNotice);
    }

    private Sub2QuotaApi GetDraftSub2(string origin)
    {
        if(sub2!=null&&sub2.Origin==origin)return sub2;
        if(draftSub2==null||draftSub2.Origin!=origin) {
            if(draftSub2!=null)draftSub2.Dispose();
            draftSub2=new Sub2QuotaApi(origin);
        }
        return draftSub2;
    }

    private bool HasSub2Session(string origin)
    {
        if(sub2SigningOut||(sub2Rejected&&sub2!=null&&sub2.Origin==origin))return false;
        try{return GetDraftSub2(origin).HasSession();}
        catch(System.ComponentModel.Win32Exception){return false;}
    }

    private async Task<string> AuthenticateSub2(string origin,string email,string secret,string challenge,CancellationToken cancellation)
    {
        if(exiting||sub2SigningOut||codexBusy)throw new InvalidOperationException("Sub2 connection unavailable.");
        var connection=GetDraftSub2(origin);
        if(challenge==null) {
            challenge=await connection.SignInAsync(email,secret,cancellation);
            if(challenge!=null)return challenge;
        } else await connection.CompleteSignInAsync(challenge,secret,cancellation);
        if(connection==sub2)sub2Rejected=false;
        return null;
    }

    private async Task SignOutSub2()
    {
        if (!useSub2 || sub2 == null || sub2SigningOut || exiting) return;
        if (codexBusy) {
            form.SetStatus("请结束当前 Codex 操作后再退出登录。", true);
            return;
        }
        var signingOut = sub2;
        sub2SigningOut = true;
        sub2Connected = false;
        ResetSource();
        try {
            bool bindingsCleared = false;
            await signingOut.ForgetAsync(CancellationToken.None, () => {
                bindingsCleared = CredentialStore.RemoveCodexBindings(signingOut.Origin, CredentialStore.Remove);
            });
            if (!exiting && !bindingsCleared)
                form.SetStatus("已退出登录，但 Windows 无法清除全部本机设备绑定。请再次选择退出登录重试。", true);
        }
        catch (System.ComponentModel.Win32Exception) {
            if (!exiting) {
                LoadSub2Connection();
                ResetSource();
                form.SetStatus("退出失败，Windows 无法删除登录凭据。", true);
            }
        }
        finally { sub2SigningOut = false; }
    }

    private void SaveKey(string next,bool memberLogin)
    {
        if (exiting || sub2SigningOut || (memberLogin ? Brand.CpaOnly : Brand.MemberOnly)) return;
        if (codexBusy) {
            form.SetKeyError("请结束当前 Codex 操作后再切换服务。");
            return;
        }
        string server;
        try { server = ServiceEndpoint.Normalize(form.ServerDraft); }
        catch (ArgumentException) { form.SetKeyError("请输入有效的 HTTPS 服务地址。"); return; }

        try {
            if (memberLogin) {
                var connection=GetDraftSub2(server);
                ServiceEndpoint.SaveSub2(server);
                ServiceEndpoint.UseSub2 = true;
                var previous=sub2;
                if(previous!=connection)sub2Rejected=false;
                sub2=connection;
                if(draftSub2==sub2)draftSub2=null;
                useSub2 = true;
                LoadSub2Connection();
                ResetSource();
                if(sub2Connected) {
                    form.SetTeamWelcome(true);
                    RegisterBrowserConnection(false);
                }
                if(previous!=null&&previous!=sub2)previous.Dispose();
                return;
            }

            string target = "CPAplus/QuotaTray/" + server;
            if (string.IsNullOrEmpty(next)) next = CredentialStore.Load(target);
            if (!QuotaApi.IsValidKey(next)) {
                form.SetKeyError("首次连接此 CPA 地址时请输入有效的 API Key。");
                return;
            }
            if (server != QuotaApi.BaseUrl || next != key) CredentialStore.Save(target,next);
            if (server != QuotaApi.BaseUrl) {
                ServiceEndpoint.Save(server);
                AccountNames.Reload();
            }
            ServiceEndpoint.UseSub2 = false;
            useSub2 = false;
            var previousApi = api;
            api = new QuotaApi();
            key = next;
            ResetSource();
            previousApi.Dispose();
        }
        catch (System.ComponentModel.Win32Exception) { form.SetKeyError("Windows 无法读取或保存连接凭据。"); }
        catch (UnauthorizedAccessException) { form.SetKeyError("无法保存服务地址。"); }
        catch (System.Security.SecurityException) { form.SetKeyError("Windows 不允许保存服务地址。"); }
    }

    private bool codexBusy;
    private CancellationTokenSource codexCancellation;
    private bool codexCommitting;
    private SwitchSession activeCockpit;
    private enum CodexAction { Choose, NewChat, CopyHistory, ResumeWindow, PreviousTeamWindow, Cli }

    private CancellationToken BeginCodexCancellation()
    {
        codexCancellation=new CancellationTokenSource();
        codexCommitting=false;
        form.SetCodexCancelable(true);
        if(activeCockpit!=null)activeCockpit.SetCancelable(true,false);
        return codexCancellation.Token;
    }

    private void BeginCodexCommit()
    {
        if(exiting||form.IsDisposed)throw new OperationCanceledException();
        form.Invoke(new Action(delegate {
            if(exiting||form.IsDisposed)throw new OperationCanceledException();
            codexCancellation.Token.ThrowIfCancellationRequested();
            codexCommitting=true;
            form.SetCodexCancelable(false);
            form.SetCodexStatus("正在写入配置与聊天记录，请稍候…");
            if(activeCockpit!=null){
                activeCockpit.SetCancelable(false,true);
                activeCockpit.StartStep("switch","正在原子写入配置与聊天记录（请勿中断）…");
            }
        }));
    }

    private void EndCodexOperation()
    {
        if(codexCancellation!=null)codexCancellation.Dispose();
        codexCancellation=null;
        codexCommitting=false;
        codexBusy=false;
        if(exiting||form.IsDisposed)return;
        form.SetCodexCancelable(false);
        form.SetCodexBusy(false);
    }

    private async Task ConnectCodex(int keyId,CodexAction action=CodexAction.Choose,long expectedMember=0,bool rebind=false)
    {
        if(exiting||sub2SigningOut)return;
        if(codexBusy){form.ShowPopup();return;}
        if(!useSub2) {
            if(!Brand.MemberOnly&&expectedMember==0&&keyId<=0) {
                await ConnectCpaCodex(action);
                return;
            }
            if(ServiceEndpoint.HostedOrigin!=null&&expectedMember==0)StartTeamSetup();
            else Configure("请先在助手中登录 Switchbox 成员账号。");
            return;
        }
        if(sub2==null) {
            if(ServiceEndpoint.HostedOrigin!=null&&expectedMember==0)StartTeamSetup();
            else Configure("请先在助手中登录 Switchbox 成员账号。");
            return;
        }
        var service=sub2;
        string origin=service.Origin;
        codexBusy=true;
        form.SetCodexBusy(true);
        bool useCockpit=action==CodexAction.ResumeWindow&&!rebind&&expectedMember==0&&service.HasSession();
        SwitchSession cockpit=null;
        if(useCockpit){
            cockpit=SwitchSession.CreateTeam(origin,delegate {var _=ConnectCodex(keyId,action,expectedMember,rebind);});
            activeCockpit=cockpit;
            form.ShowSwitchCockpit(cockpit);
            cockpit.StartStep("auth","正在检查团队登录状态与设备绑定…");
        }
        var cancellation=action==CodexAction.ResumeWindow?BeginCodexCancellation():CancellationToken.None;
        bool quitRequested=false;
        try {
            if(!service.HasSession()) {
                form.ShowKeyEditor(null,teamOrigin:origin);
                return;
            }
            form.SetCodexStatus("正在检查本机 Codex 和团队连接…");
            form.SetTeamWelcome(false);
            if(!useCockpit)form.ShowPopup();
            string home=CodexConnection.Home();
            if(Brand.MemberOnly)Directory.CreateDirectory(home);
            var connection=new CodexConnection(home,origin);
            Sub2QuotaApi.CodexOption[] options=null;
            bool historyFirst=action==CodexAction.CopyHistory||
                (action==CodexAction.Choose&&expectedMember==0);
            if(keyId<=0) {
                string binding=rebind?null:CredentialStore.Load(CodexConnection.Credential(origin));
                if(!String.IsNullOrEmpty(binding)&&!Int32.TryParse(binding,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out keyId))
                    keyId=await service.FindCodexKeyIdAsync(binding,cancellation);
                if(keyId<=0) {
                    options=await service.CodexOptionsAsync(cancellation);
                    if(options.Length==0) {
                        const string noGroup="当前成员没有可用的 GPT 分组。请联系团队管理员。";
                        form.SetCodexStatus(noGroup,true);
                        if(cockpit!=null)cockpit.CompleteFailed(new CodexSetupException(noGroup),noGroup);
                        return;
                    }
                }
            }
            if(cockpit!=null){
                cockpit.CompleteStep("auth",keyId>0?"已识别本机绑定的设备密钥":"已获取可用团队分组");
                cockpit.StartStep("catalog","正在扫描本机 Codex 应用与 CLI…");
            }
            string app=FindRunningCodexDesktop();
            string exe=CodexConnection.FindExecutable();
            if(app==null&&(action!=CodexAction.Cli||exe==null))
                app=(exe==null?null:CodexDesktop.AdjacentDesktop(exe))??await Task.Run(()=>CodexDesktop.InstalledDesktop());
            cancellation.ThrowIfCancellationRequested();
            exe=action==CodexAction.Cli?exe??CodexDesktop.BundledCli(app):CodexDesktop.BundledCli(app)??exe;
            if((action==CodexAction.Cli&&exe==null)||(action!=CodexAction.Cli&&app==null)) {
                string missing=action==CodexAction.Cli?"未检测到 Codex CLI。安装后再试。":
                    "未检测到可用的 Codex 桌面应用。请先前往团队首页（免梯子站内镜像）或 Microsoft Store 安装 Codex，再点「打开团队 Codex」。";
                form.SetCodexStatus(missing,true);
                if(cockpit!=null)cockpit.CompleteFailed(new CodexSetupException(missing),missing);
                return;
            }
            CodexDesktop desktop=null;
            Action saveTeamBinding=null;
            bool directResume=action==CodexAction.ResumeWindow&&!rebind&&expectedMember==0&&(options==null||options.Length==1);
            Func<Sub2QuotaApi.CodexOption,Task<CodexDesktop>> prepare=async delegate(Sub2QuotaApi.CodexOption option) {
                if(service!=sub2||!useSub2)return null;
                int selectedKeyId=keyId;
                if(selectedKeyId<=0) {
                    if(option==null)throw new InvalidOperationException("Codex device selection required.");
                    if(cockpit!=null)cockpit.UpdateActiveDetail("catalog","正在绑定选定的团队设备…");
                    selectedKeyId=await service.ResolveCodexDeviceAsync(option,cancellation);
                }
                string key=await service.ReadCodexKeyAsync(selectedKeyId,cancellation,expectedMember);
                bool versionFallback=false;
                string version=await Task.Run(()=>CodexConnection.ReadVersionOrFallback(exe,action!=CodexAction.Cli,out versionFallback));
                cancellation.ThrowIfCancellationRequested();
                form.SetCodexStatus("正在读取团队模型列表…");
                if(cockpit!=null)cockpit.UpdateActiveDetail("catalog","正在从团队网关同步可用模型列表（Codex "+(versionFallback?"兼容模式 "+version:(string.IsNullOrEmpty(version)?"已检测":version))+"）…");
                Action saveCatalog=null;
                string model=directResume?await connection.PrepareCatalogAsync(key,version,cancellation,write=>saveCatalog=write):
                    await connection.RefreshAsync(key,version,cancellation);
                cancellation.ThrowIfCancellationRequested();
                if(service!=sub2 || !useSub2)return null;
                saveTeamBinding=()=>{
                    if(saveCatalog!=null)saveCatalog();
                    CredentialStore.Save(CodexConnection.Credential(origin),selectedKeyId.ToString(System.Globalization.CultureInfo.InvariantCulture),"Switchbox Codex binding");
                };
                if(!directResume){saveTeamBinding();form.SetDeviceRecovery(false);}
                if(action==CodexAction.Cli) {
                    CodexDefaultProfile.ApplyProxyConfigAndAuth(home,key,config=>CodexDefaultProfile.Team(config,model,origin+"/v1",
                        CodexConnection.SupportsRemoteCatalog(version),Path.Combine(home,"sub2-team.models.json")));
                    connection.Launch(exe,key);
                    return null;
                }
                desktop=new CodexDesktop(home,exe,app,key,model,origin+"/v1",CodexConnection.SupportsRemoteCatalog(version));
                if(cockpit!=null)cockpit.CompleteStep("catalog","已同步团队模型（默认："+(string.IsNullOrEmpty(model)?"自动":model)+"）");
                return desktop;
            };
            if(action==CodexAction.Cli&&options!=null) {
                if(options.Length==1)await prepare(options[0]);
                else form.SetCodexStatus("请先点「打开团队 Codex」选择 GPT 分组。",true);
            } else if(expectedMember>0||(options!=null&&(rebind||options.Length!=1||action!=CodexAction.ResumeWindow))||action==CodexAction.Choose) {
                cancellation.ThrowIfCancellationRequested();
                form.SetCodexCancelable(false);
                if(cockpit!=null&&cockpit.State==SwitchRunState.Running)
                    cockpit.CompleteCancelled("已转入向导选择团队分组与聊天选项。");
                string binding=expectedMember>0?"成员 #"+expectedMember+" · 设备密钥 #"+keyId:null;
                var opened=await form.ShowCodexEditor(null,historyFirst,true,prepare,origin,binding,options,
                    ()=>Brand.MemberOnly&&Directory.Exists(CodexConnection.LegacyMemberHome())
                        ? CodexDesktop.ScanLegacyChats(CodexConnection.LegacyMemberHome(),app)
                        : CodexDesktop.ScanInstalledChats(home,app),action==CodexAction.ResumeWindow);
                form.SetCodexStatus(rebind&&!opened.HasValue?"本机绑定的团队设备已失效，请重新选择。":null,rebind&&!opened.HasValue);
            } else {
                if(await prepare(options==null?null:options[0])==null){
                    form.SetCodexStatus(null);
                    if(cockpit!=null&&cockpit.State==SwitchRunState.Running)cockpit.CompleteCancelled("账号环境已变更，切换已停止。");
                    return;
                }
                if(action==CodexAction.ResumeWindow) {
                    if(cockpit!=null)cockpit.StartStep("quit","检查是否有使用默认聊天目录的 Codex 进程…");
                    await desktop.OpenWithLocalHistory(text=>{
                        if(text.StartsWith("已请求 Codex 退出",StringComparison.Ordinal))quitRequested=true;
                        form.SetCodexStatus(text);
                        if(cockpit!=null){
                            if(text.StartsWith("正在写入官方格式",StringComparison.Ordinal)||text.StartsWith("正在备份并切换",StringComparison.Ordinal)){
                                cockpit.CompleteStep("quit",quitRequested?"旧 Codex 窗口已正常退出":"未检测到运行中的旧窗口",!quitRequested);
                                cockpit.StartStep("switch",text);
                            }else if(text.StartsWith("正在启动团队",StringComparison.Ordinal)){
                                cockpit.CompleteStep("switch","团队配置与 auth.json 写入完成（历史零改写）");
                                cockpit.StartStep("launch",text);
                            }else{
                                cockpit.UpdateActiveDetail("quit",text);
                            }
                        }
                    },cancellation,()=>{BeginCodexCommit();saveTeamBinding();});
                    form.SetDeviceRecovery(false);
                    SyncCodexRunMode();
                    form.SetCodexStatus("已打开团队 Codex。");
                    if(cockpit!=null)cockpit.CompleteSuccess("已切换到团队 Codex，桌面窗口正在启动。");
                }
                else if(action==CodexAction.PreviousTeamWindow)desktop.Open(isolated:ServiceEndpoint.Sub2CodexIsolated,resumeWindow:true);
                else if(action==CodexAction.NewChat)desktop.Open(isolated:true);
                else await form.ShowCodexEditor(desktop,action==CodexAction.CopyHistory,
                    scanChats:Brand.MemberOnly&&Directory.Exists(CodexConnection.LegacyMemberHome())
                        ? (Func<List<CodexDesktop.Chat>>)(()=>CodexDesktop.ScanLegacyChats(CodexConnection.LegacyMemberHome(),app)) : null);
            }
            if(action!=CodexAction.ResumeWindow&&desktop!=null)form.SetCodexStatus(null);
            if(desktop!=null && desktop.LastOpenedIsolated.HasValue &&
                action!=CodexAction.ResumeWindow && action!=CodexAction.PreviousTeamWindow)
                ServiceEndpoint.Sub2CodexIsolated=desktop.LastOpenedIsolated.Value;
        } catch(OperationCanceledException error) {
            if(!exiting){
                string msg=cancellation.IsCancellationRequested?CancelledSwitchMessage(quitRequested):"连接团队服务超时，请重试。";
                form.SetCodexStatus(msg,!cancellation.IsCancellationRequested);
                if(cockpit!=null){
                    if(cancellation.IsCancellationRequested)cockpit.CompleteCancelled(msg);
                    else cockpit.CompleteFailed(error,msg);
                }
            }
        } catch(CodexMemberMismatchException error) {
            if(cockpit!=null)cockpit.CompleteFailed(error,"助手与网页登录的成员不一致。");
            form.ShowKeyEditor(null,"助手与网页登录的成员不一致。",origin);
        } catch(CodexDeviceUnavailableException error) {
            const string msg="本机绑定的团队设备已失效，请重新选择。";
            form.SetCodexStatus(msg,true);
            if(expectedMember==0)form.SetDeviceRecovery(true);
            if(cockpit!=null){cockpit.OfferRebind=expectedMember==0;cockpit.CompleteFailed(error,msg);}
            else form.ShowSettings();
        } catch(CodexDeviceAllowanceException error) {
            const string msg="现有设备密钥的额度不足，请查看额度明细或联系团队管理员。";
            form.SetCodexStatus(msg,true);
            if(cockpit!=null)cockpit.CompleteFailed(error,msg);
        } catch(CodexSetupException error) {
            form.SetCodexStatus(error.Message,true);
            if(cockpit!=null)cockpit.CompleteFailed(error,error.Message);
        } catch(System.Net.Http.HttpRequestException error) {
            const string msg="无法连接团队 Codex。请检查网络和 GPT 分组是否可用。";
            form.SetCodexStatus(msg,true);
            if(cockpit!=null)cockpit.CompleteFailed(error,msg);
        } catch(QuotaAuthException error) {
            if(cockpit!=null)cockpit.CompleteFailed(error,"Switchbox 登录已失效。请重新登录。");
            form.ShowKeyEditor(null,"Switchbox 登录已失效。请重新登录。",origin);
        } catch(System.ComponentModel.Win32Exception error) {
            const string msg="Windows 无法保存凭据或启动选定的 Codex。";
            form.SetCodexStatus(msg,true);
            if(cockpit!=null)cockpit.CompleteFailed(error,msg);
        } catch(SystemException error) {
            const string msg="无法配置 Codex。请检查 Codex 版本、文件权限和团队配置。";
            form.SetCodexStatus(msg,true);
            if(cockpit!=null)cockpit.CompleteFailed(error,msg);
        } finally {
            if(cockpit!=null&&cockpit.State==SwitchRunState.Running)cockpit.CompleteCancelled("切换流程已结束。");
            activeCockpit=null;EndCodexOperation();
        }
    }

    private bool syncingCatalog;
    private DateTime lastCacheWrite,nextCatalogCheck;
    private int catalogGeneration;
    private async void SyncCpaCatalog(bool force)
    {
        if(exiting || useSub2 || codexBusy || syncingCatalog || String.IsNullOrEmpty(QuotaApi.BaseUrl))return;
        syncingCatalog=true;
        int stamp=catalogGeneration;
        string status=null;
        try {
            string home=CodexConnection.Home();
            DateTime modified=File.GetLastWriteTimeUtc(Path.Combine(home,"models_cache.json"));
            if(!force && modified==lastCacheWrite && DateTime.UtcNow<nextCatalogCheck)return;
            nextCatalogCheck=DateTime.UtcNow.AddHours(6);
            lastCacheWrite=modified;
            var connection=new CodexConnection(home,QuotaApi.BaseUrl);
            if(!connection.IsActiveCatalog())return;
            bool migrated=connection.MigrateLegacyCatalog();
            if(migrated) {
                status=(desktop.CodexRunning?"重启生效 · ":"")+connection.Summary;
                form.SetCatalogStatus(status);
            }
            string currentKey=key, endpoint=QuotaApi.BaseUrl;
            if(!QuotaApi.IsValidKey(currentKey))return;
            Action save=null;
            await connection.PrepareCatalogAsync(currentKey,CodexConnection.FallbackClientVersion,CancellationToken.None,write=>save=write);
            if(exiting || codexBusy || stamp!=catalogGeneration || key!=currentKey || endpoint!=QuotaApi.BaseUrl || !connection.IsActiveCatalog())return;
            connection.CommitActive(save);
            form.SetCatalogStatus((desktop.CodexRunning && (migrated || connection.Changed)?"重启生效 · ":"")+connection.Summary);
        } catch(Exception error) {
            if(!(error is SystemException || error is CodexSetupException || error is System.Net.Http.HttpRequestException))throw;
            nextCatalogCheck=DateTime.UtcNow.AddMinutes(10);
            if(!exiting && stamp==catalogGeneration)form.SetCatalogStatus(status ?? "同步失败 · 未切换模型");
        } finally {syncingCatalog=false;}
    }

    private async Task ConnectCpaCodex(CodexAction action)
    {
        catalogGeneration++;
        string rawOrigin=QuotaApi.BaseUrl;
        string cpaKey=key;
        if(String.IsNullOrEmpty(rawOrigin)||!QuotaApi.IsValidKey(cpaKey)) {
            Configure("请先在助手中连接 CPA 服务地址与密钥。");
            return;
        }
        string origin;
        try { origin=ServiceEndpoint.Normalize(rawOrigin); }
        catch(ArgumentException) {
            Configure("CPA 服务地址格式无效，请重新配置。");
            return;
        }
        codexBusy=true;
        form.SetCodexBusy(true);
        bool useCockpit=action==CodexAction.ResumeWindow;
        SwitchSession cockpit=null;
        if(useCockpit) {
            cockpit=SwitchSession.CreateTeam(origin,delegate {var _=ConnectCpaCodex(action);},cpa:true);
            activeCockpit=cockpit;
            form.ShowSwitchCockpit(cockpit);
            cockpit.StartStep("auth","核对 CPA 服务地址与 API Key…");
        }
        var cancellation=useCockpit?BeginCodexCancellation():CancellationToken.None;
        bool quitRequested=false;
        try {
            form.SetCodexStatus("正在检查本机 Codex 并同步 CPA 模型…");
            if(!useCockpit)form.ShowPopup();
            string home=CodexConnection.Home();
            var connection=new CodexConnection(home,origin);
            if(cockpit!=null) {
                connection.CatalogProgress=detail=>cockpit.UpdateActiveDetail("catalog",detail);
                cockpit.CompleteStep("auth","已识别 CPA 服务与 API Key");
                cockpit.StartStep("catalog","正在扫描本机 Codex 应用与 CLI…");
            }
            string app=FindRunningCodexDesktop();
            string exe=CodexConnection.FindExecutable();
            if(app==null&&(action!=CodexAction.Cli||exe==null))
                app=(exe==null?null:CodexDesktop.AdjacentDesktop(exe))??await Task.Run(()=>CodexDesktop.InstalledDesktop());
            cancellation.ThrowIfCancellationRequested();
            exe=action==CodexAction.Cli?exe??CodexDesktop.BundledCli(app):CodexDesktop.BundledCli(app)??exe;
            if((action==CodexAction.Cli&&exe==null)||(action!=CodexAction.Cli&&app==null)) {
                string missing=action==CodexAction.Cli?"未检测到 Codex CLI。安装后再试。":
                    "未检测到可用的官方 Codex 桌面应用。请先从 Microsoft Store 或 OpenAI 官网安装 Codex，再点「打开 CPA Codex」。";
                form.SetCodexStatus(missing,true);
                if(cockpit!=null)cockpit.CompleteFailed(new CodexSetupException(missing),missing);
                return;
            }
            bool versionFallback=false;
            string version=await Task.Run(()=>CodexConnection.ReadVersionOrFallback(exe,action!=CodexAction.Cli,out versionFallback));
            cancellation.ThrowIfCancellationRequested();
            form.SetCodexStatus("正在从 CPA 服务拉取可用模型…");
            if(cockpit!=null)cockpit.UpdateActiveDetail("catalog","正在从 "+origin+"/v1/models 同步可用模型（Codex "+(versionFallback?"兼容模式 "+version:(string.IsNullOrEmpty(version)?"已检测":version))+"）…");
            Action saveCatalog=null;
            string model=(useCockpit||action==CodexAction.Cli)?await connection.PrepareCatalogAsync(cpaKey,version,cancellation,write=>saveCatalog=write):
                await connection.RefreshAsync(cpaKey,version,cancellation);
            cancellation.ThrowIfCancellationRequested();
            origin=connection.LaunchOrigin;
            if(useSub2||key!=cpaKey||QuotaApi.BaseUrl!=rawOrigin) {
                form.SetCodexStatus(null);
                if(cockpit!=null&&cockpit.State==SwitchRunState.Running)cockpit.CompleteCancelled("账号环境已变更，切换已停止。");
                return;
            }
            if(action==CodexAction.Cli) {
                CodexDefaultProfile.ApplyProxyConfigAndAuth(home,cpaKey,config=>CodexDefaultProfile.WithSelection(CodexDefaultProfile.Team(config,model,origin+"/v1",
                    CodexConnection.SupportsRemoteCatalog(version),Path.Combine(home,"sub2-team.models.json"),fast:connection.Fast),model,connection.Effort),null,saveCatalog);
                form.SetCatalogStatus(connection.Summary);
                connection.Launch(exe,cpaKey);
                form.SetCodexStatus("已启动 CPA Codex CLI（默认模型："+model+"）。");
                return;
            }
            var desktop=new CodexDesktop(home,exe,app,cpaKey,model,origin+"/v1",CodexConnection.SupportsRemoteCatalog(version));
            if(cockpit!=null)cockpit.CompleteStep("catalog","已同步 CPA 模型（默认："+model+"）"+(origin==rawOrigin?"":" · 备用线路"));
            if(action==CodexAction.ResumeWindow) {
                if(cockpit!=null)cockpit.StartStep("quit","检查是否有运行中的 Codex 窗口…");
                await desktop.OpenWithLocalHistory(text=>{
                    if(text.StartsWith("已请求 Codex 退出",StringComparison.Ordinal))quitRequested=true;
                    form.SetCodexStatus(text);
                    if(cockpit!=null) {
                        if(text.StartsWith("正在写入官方格式",StringComparison.Ordinal)||text.StartsWith("正在备份并切换",StringComparison.Ordinal)) {
                            cockpit.CompleteStep("quit",quitRequested?"旧 Codex 窗口已正常退出":"未检测到运行中的旧窗口",!quitRequested);
                            cockpit.StartStep("switch",text);
                        } else if(text.StartsWith("正在启动 CPA",StringComparison.Ordinal)||text.StartsWith("正在启动团队",StringComparison.Ordinal)) {
                            cockpit.CompleteStep("switch","CPA 配置与 auth.json 写入完成（历史零改写）");
                            cockpit.StartStep("launch",text);
                        } else {
                            cockpit.UpdateActiveDetail("quit",text);
                        }
                    }
                },cancellation,BeginCodexCommit,saveCatalog,connection.Effort,connection.Fast);
                form.SetCatalogStatus(connection.Summary);
                SyncCodexRunMode();
                form.SetCodexStatus("已打开 CPA Codex。");
                if(cockpit!=null)cockpit.CompleteSuccess("已切换到 CPA Codex，桌面窗口正在启动。");
            }
            else if(action==CodexAction.PreviousTeamWindow)desktop.Open(isolated:ServiceEndpoint.Sub2CodexIsolated,resumeWindow:true);
            else if(action==CodexAction.NewChat)desktop.Open(isolated:true);
            else await form.ShowCodexEditor(desktop,action==CodexAction.CopyHistory);
            if(action!=CodexAction.ResumeWindow)form.SetCodexStatus(null);
        } catch(OperationCanceledException error) {
            if(!exiting) {
                string msg=cancellation.IsCancellationRequested?CancelledSwitchMessage(quitRequested):"连接 CPA 服务超时，请重试。";
                form.SetCodexStatus(msg,!cancellation.IsCancellationRequested);
                if(cockpit!=null) {
                    if(cancellation.IsCancellationRequested)cockpit.CompleteCancelled(msg);
                    else cockpit.CompleteFailed(error,msg);
                }
            }
        } catch(CodexSetupException error) {
            form.SetCodexStatus(error.Message,true);
            if(cockpit!=null)cockpit.CompleteFailed(error,error.Message);
        } catch(System.Net.Http.HttpRequestException error) {
            const string msg="无法连接 CPA 服务获取模型列表。请检查网络和代理设置。";
            form.SetCodexStatus(msg,true);
            if(cockpit!=null)cockpit.CompleteFailed(error,msg);
        } catch(System.ComponentModel.Win32Exception error) {
            const string msg="Windows 无法保存凭据或启动选定的 Codex。";
            form.SetCodexStatus(msg,true);
            if(cockpit!=null)cockpit.CompleteFailed(error,msg);
        } catch(SystemException error) {
            const string msg="无法配置 CPA Codex。请检查 Codex 版本与文件权限。";
            form.SetCodexStatus(msg,true);
            if(cockpit!=null)cockpit.CompleteFailed(error,msg);
        } finally {
            if(cockpit!=null&&cockpit.State==SwitchRunState.Running)cockpit.CompleteCancelled("切换流程已结束。");
            activeCockpit=null;EndCodexOperation();
        }
    }

    private async void OpenPersonalCodex(bool officialLogin=false,bool deviceLogin=false,string officialSlotId=null,bool prepareNewLogin=false)
    {
        if(exiting)return;
        if(codexBusy){form.ShowPopup();return;}
        codexBusy=true;
        form.SetCodexBusy(true);
        SwitchSession cockpit=null;
        if(officialLogin){
            cockpit=SwitchSession.CreateOfficial(deviceLogin,delegate {OpenPersonalCodex(true,deviceLogin,officialSlotId,prepareNewLogin);});
            activeCockpit=cockpit;
            form.ShowSwitchCockpit(cockpit);
            cockpit.StartStep("detect","定位本机配置目录与 Codex 桌面应用安装路径…");
        }
        var cancellation=officialLogin?BeginCodexCancellation():CancellationToken.None;
        bool quitRequested=false;
        try {
            if(officialLogin) {
                form.SetCodexStatus(prepareNewLogin?"正在检查本机 Codex，准备登录新官方账号…":"正在检查本机 Codex，准备打开官方模式…");
                string nativeHome=CodexConnection.Home();
                if(Brand.MemberOnly)Directory.CreateDirectory(nativeHome);
                if(cockpit!=null)cockpit.UpdateActiveDetail("detect","正在扫描本机已安装的 Codex 桌面应用…");
                string foundExe=CodexConnection.FindExecutable();
                string officialApp=FindRunningCodexDesktop()??(foundExe==null?null:CodexDesktop.AdjacentDesktop(foundExe))??await Task.Run(()=>CodexDesktop.InstalledDesktop());
                cancellation.ThrowIfCancellationRequested();
                if(exiting)return;
                if(officialApp==null)throw new CodexSetupException(Brand.CpaOnly
                    ?"未检测到官方 Codex 桌面应用。请先从 Microsoft Store 或 OpenAI 官网安装。"
                    :"未检测到官方 Codex 桌面应用。请先前往团队首页（免梯子站内镜像）或 Microsoft Store 安装。");
                if(cockpit!=null){
                    cockpit.CompleteStep("detect","已找到 Codex 桌面应用");
                    cockpit.StartStep("quit","检查是否有运行中的旧 Codex 窗口…");
                }
                var official=CodexDesktop.PersonalLaunch(officialApp,nativeHome);
                await CodexDesktop.PrepareHistorySwitch(officialApp,nativeHome,text=>{
                    if(text.StartsWith("已请求 Codex 退出",StringComparison.Ordinal))quitRequested=true;
                    form.SetCodexStatus(text);
                    if(cockpit!=null)cockpit.UpdateActiveDetail("quit",text);
                },cancellation);
                if(exiting)return;
                string switchMsg=prepareNewLogin?"正在备份现有官方账号并清空当前登录以登录新账号…":"正在恢复官方配置与所选账号登录态…";
                if(cockpit!=null){
                    cockpit.CompleteStep("quit",quitRequested?"旧 Codex 窗口已正常退出":"未检测到运行中的旧窗口",!quitRequested);
                    cockpit.StartStep("switch",switchMsg);
                }
                form.SetCodexStatus(switchMsg);
                if(Brand.CpaOnly && !String.IsNullOrEmpty(QuotaApi.BaseUrl)) {
                    catalogGeneration++;
                    try { new CodexConnection(nativeHome,QuotaApi.BaseUrl).RememberSelection(); }
                    catch(SystemException) { form.SetCatalogStatus("未能保存上次模型选择"); }
                }
                await Task.Run(()=>CodexDefaultProfile.ApplyOfficialConfigAndAuth(nativeHome,BeginCodexCommit,officialSlotId,prepareNewLogin));
                if(exiting)return;
                RefreshOfficialAccounts();
                if(cockpit!=null)cockpit.CompleteStep("switch",prepareNewLogin?"已清空当前登录，保留原有已保存账号（历史零改写）":"官方配置与登录态已恢复（历史零改写）");
                if(deviceLogin) {
                    if(cockpit!=null)cockpit.StartStep("device","正在启动设备码登录终端，请按提示完成授权…");
                    var login=CodexDesktop.OfficialDeviceLogin(officialApp,official);
                    form.SetCodexStatus("请在 Codex 终端中完成设备码登录…");
                    using(var process=System.Diagnostics.Process.Start(login)) {
                        codexCommitting=false;
                        form.SetCodexCancelable(true);
                        if(cockpit!=null)cockpit.SetCancelable(true,false);
                        int code;
                        using(cancellation.Register(()=>{
                            try {if(!process.HasExited)process.Kill();}
                            catch(System.ComponentModel.Win32Exception) { }
                            catch(InvalidOperationException) { }
                        })) {
                            code=await Task.Run(()=>{process.WaitForExit();return process.ExitCode;});
                        }
                        if(exiting)return;
                        if(cancellation.IsCancellationRequested){
                            const string cancelDev="已切换到官方配置，设备码登录已取消。";
                            form.SetCodexStatus(cancelDev);
                            if(cockpit!=null)cockpit.CompleteCancelled(cancelDev);
                            return;
                        }
                        if(code!=0)
                            throw new CodexSetupException("设备码登录未完成（退出码 "+code+"）。请确认 ChatGPT 已启用设备码登录。");
                        if(cockpit!=null)cockpit.CompleteStep("device","设备码授权已完成");
                    }
                }
                if(cockpit!=null)cockpit.StartStep("launch","正在拉起官方 Codex 桌面窗口…");
                CodexDesktop.StartHistoryDesktop(official,nativeHome,officialApp);
                SyncCodexRunMode();
                RefreshOfficialAccounts();
                form.SetCodexStatus(prepareNewLogin?"已打开官方 Codex，请登录新账号（登录后将自动保存）。":"已打开官方 Codex。");
                if(cockpit!=null)cockpit.CompleteSuccess(prepareNewLogin?"官方 Codex 已启动，登录后将自动归档到官方账号列表。":"已切换到官方 Codex，窗口正在启动。");
                return;
            }
            string exe=CodexConnection.FindExecutable();
            string app=(exe==null?null:CodexDesktop.AdjacentDesktop(exe)) ??
                FindRunningCodexDesktop() ?? await Task.Run(()=>CodexDesktop.InstalledDesktop());
            if(exiting)return;
            if(app==null)throw new InvalidOperationException("Codex Desktop is not installed.");
            string home=CodexConnection.Home();
            if(Brand.MemberOnly)Directory.CreateDirectory(home);
            var start=CodexDesktop.PersonalLaunch(app,home);
            CodexDesktop.StartDesktopProcess(start,app).Dispose();
        } catch(OperationCanceledException) {
            if(!exiting){
                string msg=CancelledSwitchMessage(quitRequested);
                form.SetCodexStatus(msg);
                if(cockpit!=null)cockpit.CompleteCancelled(msg);
            }
        } catch(CodexSetupException error) {
            if(!exiting) {
                form.SetCodexStatus(error.Message,true);
                if(cockpit!=null)cockpit.CompleteFailed(error,error.Message);
                else form.ShowPopup();
            }
        } catch(System.ComponentModel.Win32Exception error) {
            if(!exiting) {
                string msg="Windows 无法启动官方 Codex（系统错误 "+error.NativeErrorCode+"）。";
                form.SetCodexStatus(msg,true);
                if(cockpit!=null)cockpit.CompleteFailed(error,msg);
                else form.ShowPopup();
            }
        } catch(SystemException error) {
            const string msg="无法打开个人 Codex。请确认官方桌面应用已安装。";
            form.SetCodexStatus(msg,true);
            if(cockpit!=null)cockpit.CompleteFailed(error,msg);
            else form.ShowPopup();
        } finally {activeCockpit=null;EndCodexOperation();}
    }

    private static string CancelledSwitchMessage(bool quitRequested)
    {
        return quitRequested?"已停止切换。此前发出的退出请求仍可能关闭 Codex。":"已取消切换。";
    }

    private static string FindRunningCodexDesktop()
    {
        foreach(string name in new[]{"ChatGPT","Codex"}) {
            foreach(var process in System.Diagnostics.Process.GetProcessesByName(name)) {
                using(process) {
                    try {
                        if(DesktopFacts.CodexProcess((uint)process.Id))return process.MainModule.FileName;
                    } catch(System.ComponentModel.Win32Exception) { }
                    catch(InvalidOperationException) { }
                }
            }
        }
        return null;
    }

    private async Task RecoverLocalHistory(string home)
    {
        if(exiting||codexBusy)return;
        codexBusy=true;
        form.SetCodexBusy(true);
        form.SetCodexStatus("正在恢复未完成的聊天记录切换…");
        var currentCockpit=activeCockpit;
        if(currentCockpit!=null)currentCockpit.AppendStatus("恢复","开始恢复未完成的聊天记录切换…");
        try {
            if(FindRunningCodexDesktop()!=null)
                throw new CodexSetupException("请先关闭 Codex 桌面窗口，再恢复聊天记录。");
            await Task.Run(()=>CodexHistorySwitch.RecoverPending(home));
            const string ok="待恢复的切换记录已处理。可以重新打开 Codex。";
            form.SetCodexStatus(ok);
            if(currentCockpit!=null){currentCockpit.OfferRecoverHistory=false;currentCockpit.AppendStatus("恢复",ok);}
        } catch(CodexSetupException error) {
            form.SetCodexStatus(error.Message,true);
            if(currentCockpit!=null)currentCockpit.AppendStatus("恢复失败",error.Message);
        }
        catch(SystemException) {
            const string fail="暂时无法恢复聊天记录。请确认 Codex 已关闭、历史目录可写后重试。";
            form.SetCodexStatus(fail,true);
            if(currentCockpit!=null)currentCockpit.AppendStatus("恢复失败",fail);
        }
        finally {codexBusy=false;if(!exiting&&!form.IsDisposed){form.SetCodexBusy(false);form.RefreshVisibleHistory();}}
    }

    private async Task SelectPreference(string alias)
    {
        if(exiting||useSub2||!active||key==null||(request!=null&&!readingCache))return;
        int version=++generation;
        var previous=request;request=null;if(previous!=null)previous.Cancel();
        var cancellation=new CancellationTokenSource();request=cancellation;readingCache=false;form.SetBusy(true);
        try {
            form.SetReadFeedback("正在切换调用账号…");
            var data=await api.SelectAccountAsync(key,alias,cancellation.Token);
            if(exiting||generation!=version)return;
            if(data.selection==null)throw new InvalidOperationException("Missing selection response.");
            strip.UpdateData(data,null);
            lastSelectionMode=data.selection.mode;
            lastSelectionAlias=data.selection.alias;
            if(alias!=null&&data.selection.mode=="manual"&&data.selection.alias==alias)strip.SelectAccount(alias);
            else if(data.selection.mode=="auto")strip.SelectDefaultAccount();
            form.ShowAccounts(data,strip.SelectedAlias);
            form.SetReadFeedback(data.selection.mode=="manual"?"已设为优先调用账号。":"已恢复按优先级自动排序。");
        }
        catch(QuotaAuthException){if(!exiting&&generation==version){timer.Stop();form.ClearAccounts();strip.UpdateData(null,"密钥不可用");form.SetStatus("密钥无效或绑定已变更，请重新连接。",true);}}
        catch(System.Net.Http.HttpRequestException){SelectionFailed(version);}
        catch(OperationCanceledException){SelectionFailed(version);}
        catch(InvalidOperationException){SelectionFailed(version);}
        catch(ArgumentException){SelectionFailed(version);}
        finally {if(request==cancellation){request=null;if(!exiting)form.SetBusy(false);}cancellation.Dispose();}
    }

    private void SelectionFailed(int version){if(!exiting&&generation==version)form.SetReadFeedback("切换未确认，请刷新账号状态后重试。");}

    internal async Task Refresh(bool manual=false)
    {
        if (exiting) return;
        if(request!=null){
            if(!manual||!readingCache)return;
            generation++;var previous=request;request=null;previous.Cancel();
        }
        if(!active||!HasConnection){if(manual)form.SetReadFeedback(!HasConnection?(useSub2?"请先连接 Switchbox 成员账号。":"请先在设置中连接密钥。"):"Codex 未运行，额度查询已暂停。");return;}
        readAttempts++;
        int version = generation;
        var cancellation = new CancellationTokenSource();
        request = cancellation;
        readingCache=!manual;form.SetBusy(manual);
        try
        {
            if(manual&&!useSub2)form.SetReadFeedback("正在查询额度…");
            var alias=strip.SelectedAlias;
            var data = useSub2 ? await sub2.ReadAsync(cancellation.Token)
                : manual&&alias!=null?await api.RefreshAsync(key,alias,cancellation.Token):await api.ReadAsync(key,cancellation.Token);
            if (exiting || generation != version) return;
            strip.UpdateData(data,null);
            if(data.selection!=null) {
                string nextMode=data.selection.mode;
                string nextAlias=data.selection.alias;
                bool selectionChanged=nextMode!=lastSelectionMode||nextAlias!=lastSelectionAlias;
                bool firstSelection=lastSelectionMode==null;
                lastSelectionMode=nextMode;
                lastSelectionAlias=nextAlias;
                if(selectionChanged||firstSelection) {
                    if(nextMode=="manual"&&!string.IsNullOrEmpty(nextAlias))strip.SelectAccount(nextAlias);
                    else if(nextMode=="auto"&&(!firstSelection||string.IsNullOrEmpty(strip.SelectedAlias)))strip.SelectDefaultAccount();
                }
            }
            form.ShowAccounts(data,strip.SelectedAlias);
            SyncCodexRunMode();
            if(Brand.CpaOnly)SyncCpaCatalog(manual);
            if(manual) {
                string feedback=useSub2?"团队额度已更新。":AccountPresentation.RefreshFeedback(data);
                if(Brand.CpaOnly && api.LastRead!=null && (api.LastRead.Contains("WinHTTP") || api.LastRead.Contains("备用线路")))feedback+=" "+api.LastRead;
                form.SetReadFeedback(feedback);
            }
            tray.Text = TruncateTray((useSub2 ? Brand.QuotaTitle+" · 个人预算" : Brand.QuotaTitle+" · " + data.accounts.Count + " 个绑定账号")+ModeTraySuffix());
            if((DateTimeOffset.UtcNow-lastUpdateCheckAt)>=TimeSpan.FromHours(6)){var _=CheckForUpdatesAsync(false);}
        }
        catch (QuotaAuthException error)
        {
            if (exiting || generation != version) return;
            timer.Stop();
            form.ClearAccounts();
            if (useSub2) {
                sub2Rejected = true;
                sub2Connected = false;
                form.SetSource(sub2.Origin,false,key);
                strip.UpdateData(null,"请重新登录");
                form.SetStatus("Switchbox 登录失效或无权查看，请重新登录成员账号。",true);
            } else {
                strip.UpdateData(null,"密钥不可用");
                form.SetStatus(error.Unbound ? "密钥未绑定账号。请切换密钥，或联系管理员。" : "密钥无效或已撤销。请切换密钥。", true);
            }
            tray.Text = SourceLabel+" · 连接需要处理";
        }
        catch (OperationCanceledException)
        {
            ReadFailed(version,true);
        }
        catch (System.ComponentModel.Win32Exception) { ReadFailed(version); }
        catch (System.Net.Http.HttpRequestException) { ReadFailed(version); }
        catch (InvalidOperationException) { ReadFailed(version); }
        catch (ArgumentException) { ReadFailed(version); }
        finally
        {
            if (request == cancellation) { request = null; if (!exiting) form.SetBusy(false); }
            cancellation.Dispose();
            if(!exiting)WriteActivityEvidence();
        }
    }

    private void ReadFailed(int version,bool timeout=false)
    {
        if (!exiting && generation == version) {
            string message=timeout?"查询超时":"暂时无法连接";
            bool retained=strip.CurrentData!=null;strip.UpdateData(strip.CurrentData,message);
            tray.Text=TruncateTray(SourceLabel+" · "+message);
            if(Brand.CpaOnly && !String.IsNullOrEmpty(api.LastRead))message+="（"+api.LastRead+"）";
            form.SetStatus(message+(retained?"，显示上次结果；将自动重试。":"，将自动重试。"),true);
        }
    }

    protected override void ExitThreadCore()
    {
        if (installingApp) return;
        exiting = true;
        timer.Stop(); timer.Dispose();
        if (codexCancellation != null) { try { codexCancellation.Cancel(); } catch (ObjectDisposedException) { } }
        desktop.Dispose(); strip.Close();strip.Dispose();
        if (request != null) request.Cancel();
        tray.Visible = false; tray.Dispose();menu.Dispose();
        api.Dispose(); if(sub2!=null)sub2.Dispose(); if(draftSub2!=null)draftSub2.Dispose(); form.AllowClose = true; form.Close(); icon.Dispose();
        base.ExitThreadCore();
    }
}
