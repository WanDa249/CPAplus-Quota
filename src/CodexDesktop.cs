using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed class CodexDesktop
{
    private const string Provider = "sub2-team";
    private const string WrapperCli = "SUB2_DESKTOP_REAL_CLI";
    private const string WrapperConfig = "SUB2_DESKTOP_CONFIG_OVERRIDES";
    private const int RolloutIdStart = 28; // "rollout-" and the 19-character timestamp, then a hyphen.
    private const int RolloutIdLength = 36;
    private readonly string home, cli, app, key;
    private readonly string model,baseUrl;
    private readonly bool remoteCatalog;
    private readonly string[] overrides;
    private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };

    internal CodexDesktop(string home, string cli, string app, string key, string model, string baseUrl)
        : this(home,cli,app,key,model,baseUrl,false) {}

    internal CodexDesktop(string home, string cli, string app, string key, string model, string baseUrl,bool remoteCatalog)
    {
        this.home = Path.GetFullPath(home);
        this.cli = string.IsNullOrEmpty(cli) ? null : Path.GetFullPath(cli);
        this.app = Path.GetFullPath(app);
        this.key = key;
        this.model=model;
        this.baseUrl=baseUrl;
        this.remoteCatalog=remoteCatalog;
        if (!File.Exists(this.app)) throw new FileNotFoundException("Codex Desktop is not installed.");
        overrides = new[] {
            "model_provider=" + json.Serialize(Provider), "model=" + json.Serialize(model),
            remoteCatalog
                ? "model_providers.sub2-team.model_catalog_url=" + json.Serialize(baseUrl+"/models")
                : "model_catalog_json=" + json.Serialize(Path.Combine(this.home, Provider + ".models.json")),
            "model_providers.sub2-team.name=" + (Brand.CpaOnly ? "\"CPAplus\"" : "\"Switchbox Team\""),
            "model_providers.sub2-team.base_url=" + json.Serialize(baseUrl),
            "model_providers.sub2-team.env_key=\"SUB2_CODEX_API_KEY\"",
            "model_providers.sub2-team.wire_api=\"responses\"", "model_providers.sub2-team.supports_websockets=false",
            "model_providers.sub2-team.requires_openai_auth=false",
            "shell_environment_policy.exclude=[\"SUB2_CODEX_API_KEY\",\"CODEX_API_KEY\",\"OPENAI_API_KEY\",\"SWITCHBOX_MODEL_KEY\"]"
        }.SelectMany(value => new[] { "-c", value }).ToArray();
    }

    private static string cachedInstalledDesktop;

    internal static string AdjacentDesktop(string cli)
    {
        if (string.IsNullOrEmpty(cli)) return null;
        var directory = Directory.GetParent(Path.GetDirectoryName(cli));
        if (directory == null || !String.Equals(directory.Name,"app",StringComparison.OrdinalIgnoreCase)) return null;
        foreach (string name in new[] { "ChatGPT.exe", "Codex.exe" })
        {
            var candidate = Path.Combine(directory.FullName, name);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private const string CodexPackageFamily = "OpenAI.Codex_2p2nqsd0c76g0";

    internal static string DesktopAlias()
    {
        return DesktopAlias(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    }

    internal static string DesktopAlias(string localAppData)
    {
        if (string.IsNullOrEmpty(localAppData)) return null;
        string root = Path.Combine(localAppData, "Microsoft", "WindowsApps");
        foreach (string candidate in new[] {
            Path.Combine(root, CodexPackageFamily, "chatgpt-desktop.exe"),
            Path.Combine(root, "chatgpt-desktop.exe")
        }) {
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    internal static string LaunchExecutable(string app)
    {
        return LaunchExecutable(app, DesktopFacts.IsInstalledCodexImage(app), DesktopAlias());
    }

    internal static string LaunchExecutable(string app, bool isWindowsAppsImage, string alias)
    {
        if (isWindowsAppsImage && !string.IsNullOrEmpty(alias)) return alias;
        return app;
    }

    internal static string InstalledDesktop()
    {
        string cached = cachedInstalledDesktop;
        if (!string.IsNullOrEmpty(cached) && File.Exists(cached)) return cached;
        string powershell=Path.Combine(Environment.SystemDirectory,
            "WindowsPowerShell","v1.0","powershell.exe");
        var start=new ProcessStartInfo(powershell,
            "-NoLogo -NoProfile -NonInteractive -Command \"[Console]::OutputEncoding=[Text.Encoding]::UTF8; (Get-AppxPackage -Name OpenAI.Codex).InstallLocation\"") {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, StandardOutputEncoding=Encoding.UTF8
        };
        string found = null;
        try {
            using(var process=Process.Start(start)) {
                var output=process.StandardOutput.ReadToEndAsync();
                if(!process.WaitForExit(6000)) {
                    process.Kill();
                } else if(process.ExitCode==0) {
                    found = output.GetAwaiter().GetResult().Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)
                        .Where(Path.IsPathRooted)
                        .SelectMany(path=>new[]{Path.Combine(path,"app","ChatGPT.exe"),Path.Combine(path,"app","Codex.exe")})
                        .FirstOrDefault(File.Exists);
                }
            }
        } catch(System.ComponentModel.Win32Exception) { }
        if (string.IsNullOrEmpty(found)) found = DesktopAlias();
        if (!string.IsNullOrEmpty(found)) cachedInstalledDesktop = found;
        return found;
    }

    internal static string BundledCli(string desktop)
    {
        if(desktop==null)return null;
        var cli=Path.Combine(Path.GetDirectoryName(desktop),"resources","codex.exe");
        return File.Exists(cli)?cli:null;
    }

    // Quote arguments for Windows CommandLineToArgvW, including a backslash before a closing quote.
    private static string Arguments(IEnumerable<string> values)
    {
        return String.Join(" ", values.Select(value => "\"" +
            System.Text.RegularExpressions.Regex.Replace(value, @"(\\*)(""|$)", match =>
                match.Groups[1].Value + match.Groups[1].Value + (match.Groups[2].Length == 0 ? "" : "\\\"")) + "\""));
    }

    private ProcessStartInfo Start(string exe, IEnumerable<string> args,string runHome)
    {
        var start = new ProcessStartInfo(exe, Arguments(args)) { UseShellExecute=false, WorkingDirectory=runHome };
        start.EnvironmentVariables["CODEX_HOME"] = runHome;
        start.EnvironmentVariables["SUB2_CODEX_API_KEY"] = key;
        return start;
    }

    internal static bool TryRunDesktopCli(string[] args, out int code)
    {
        string exe = Environment.GetEnvironmentVariable(WrapperCli);
        string config = Environment.GetEnvironmentVariable(WrapperConfig);
        code = 2;
        if (exe == null || config == null || args.Length == 0 ||
            (!args.Contains("app-server") && !args.Contains("--version") && !args.Contains("-V"))) return false;
        if (!Path.IsPathRooted(exe) || !File.Exists(exe) ||
            String.Equals(exe, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase)) return true;

        var prefix = args.Contains("app-server")
            ? new JavaScriptSerializer().Deserialize<string[]>(config)
            : new string[0];
        var start = new ProcessStartInfo(exe, Arguments(prefix.Concat(args))) {
            UseShellExecute=false, CreateNoWindow=true,
            RedirectStandardInput=true, RedirectStandardOutput=true, RedirectStandardError=true
        };
        start.EnvironmentVariables.Remove(WrapperCli);
        start.EnvironmentVariables.Remove(WrapperConfig);
        using (var child = Process.Start(start)) {
            var stdout = Transfer(child.StandardOutput.BaseStream,Console.OpenStandardOutput());
            var stderr = Transfer(child.StandardError.BaseStream,Console.OpenStandardError());
            if (args.Contains("app-server")) {
                Task.Run(async delegate {
                    try { await Transfer(Console.OpenStandardInput(),ProtocolInput(child)); }
                    catch (IOException) { }
                    catch (ObjectDisposedException) { }
                    finally { try { child.StandardInput.Close(); } catch (IOException) { } }
                });
            } else child.StandardInput.Close();
            child.WaitForExit();
            Task.WaitAll(stdout,stderr);
            code=child.ExitCode;
        }
        return true;
    }

    private static Stream ProtocolInput(Process process)
    {
        var writer = process.StandardInput;
        var input = writer.BaseStream;
        // .NET Framework can write an encoding preamble when it creates stdin.
        // Keep it on a separate frame instead of prefixing the first JSON request.
        if (writer.Encoding.GetPreamble().Length != 0) {
            input.WriteByte((byte)'\n');
            input.Flush();
        }
        return input;
    }

    private static async Task Transfer(Stream source, Stream destination)
    {
        var buffer = new byte[8192];
        int length;
        while ((length=await source.ReadAsync(buffer,0,buffer.Length))>0) {
            await destination.WriteAsync(buffer,0,length);
            await destination.FlushAsync();
        }
    }

    internal static ProcessStartInfo PersonalLaunch(string app,string personalHome)
    {
        string workDir=Directory.Exists(personalHome)?personalHome:Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var start=new ProcessStartInfo(LaunchExecutable(app)) {UseShellExecute=false,WorkingDirectory=workDir};
        start.EnvironmentVariables["CODEX_HOME"]=personalHome;
        foreach(string name in new[]{"SUB2_CODEX_API_KEY","SWITCHBOX_MODEL_KEY","CODEX_API_KEY","CODEX_ACCESS_TOKEN","OPENAI_API_KEY","OPENAI_BASE_URL","CODEX_ELECTRON_USER_DATA_PATH"})
            start.EnvironmentVariables.Remove(name);
        if(start.EnvironmentVariables.ContainsKey(WrapperConfig)) {
            start.EnvironmentVariables.Remove("CODEX_CLI_PATH");
            start.EnvironmentVariables.Remove("CODEX_APP_RUNTIME_CLI_PATH");
        }
        start.EnvironmentVariables.Remove(WrapperCli);
        start.EnvironmentVariables.Remove(WrapperConfig);
        return start;
    }

    internal static ProcessStartInfo ProfileDesktopLaunch(string app,string home)
    {
        // Use the default Electron user-data-dir so Codex holds the single OS instance lock
        // (clicking notifications, taskbar icon, Start menu, or Skydive focuses this window
        // instead of spawning a second unauthenticated "Sign in to ChatGPT" window).
        EnsureLocalDirectory(home);
        var start=PersonalLaunch(app,home);
        foreach(string name in new[]{"CODEX_CLI_PATH","CODEX_APP_RUNTIME_CLI_PATH","CODEX_ELECTRON_USER_DATA_PATH",
            "CODEX_ACCESS_TOKEN","CODEX_API_KEY","OPENAI_API_KEY","OPENAI_BASE_URL",
            "OPENAI_IDENTITY_TOKEN_FILE","OPENAI_IDENTITY_TOKEN_SOURCE",
            "CODEX_APP_SERVER_CHATGPT_BASE_URL","CODEX_APP_SERVER_LOGIN_ISSUER","CODEX_APP_SERVER_LOGIN_CLIENT_ID",
            "CODEX_REFRESH_TOKEN_URL_OVERRIDE","CODEX_REVOKE_TOKEN_URL_OVERRIDE"})
            start.EnvironmentVariables.Remove(name);
        return start;
    }

    internal static ProcessStartInfo OfficialDeviceLogin(string app,ProcessStartInfo desktop)
    {
        string cli=BundledCli(app);
        if(cli==null)throw new CodexSetupException("未找到官方 Codex 登录组件，请更新官方 Codex。");
        var login=new ProcessStartInfo(cli,"login --device-auth") {
            UseShellExecute=false,WorkingDirectory=desktop.EnvironmentVariables["CODEX_HOME"]
        };
        login.EnvironmentVariables.Clear();
        foreach(string name in desktop.EnvironmentVariables.Keys)
            login.EnvironmentVariables[name]=desktop.EnvironmentVariables[name];
        return login;
    }

    internal bool? LastOpenedIsolated {get;private set;}

    private static async Task RequestDesktopQuit(Process desktop,CancellationToken cancellation,Action onQuit)
    {
        try {
            if(desktop.HasExited)return;
            bool quitRequested=false;
            IntPtr window=IntPtr.Zero;
            try { desktop.Refresh(); window=desktop.MainWindowHandle; } catch(InvalidOperationException) { if(desktop.HasExited)return; }
            if(window!=IntPtr.Zero) {
                if(DesktopFacts.IsIconic(window))DesktopFacts.ShowWindowAsync(window,9);
                for(int attempt=0;attempt<4;attempt++) {
                    cancellation.ThrowIfCancellationRequested();
                    DesktopFacts.SetForegroundWindow(window);
                    if(DesktopFacts.GetForegroundWindow()==window) {
                        // Windows Codex registers Ctrl+Q for native Quit (unlike WM_CLOSE which hides to tray).
                        SendKeys.SendWait("^q");
                        quitRequested=true;
                        onQuit();
                        break;
                    }
                    await Task.Delay(80,cancellation);
                    if(desktop.HasExited)return;
                }
                if(!quitRequested) {
                    try {
                        if(desktop.CloseMainWindow()) {
                            quitRequested=true;
                            onQuit();
                        }
                    } catch(InvalidOperationException) { if(desktop.HasExited)return; }
                }
            }
            if(quitRequested) {
                var grace=Stopwatch.StartNew();
                while(grace.ElapsedMilliseconds<3200) {
                    if(desktop.HasExited)return;
                    await Task.Delay(120,cancellation);
                }
            }
        } catch(InvalidOperationException) {
            if(!desktop.HasExited)throw;
        }
    }

    private static void TerminateDesktopProcessTree(Process desktop)
    {
        int pid;
        try {
            if(desktop.HasExited)return;
            pid=desktop.Id;
        } catch(InvalidOperationException) { return; }
        try {
            var kill=new ProcessStartInfo("taskkill.exe","/PID "+pid+" /T /F") {
                UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardOutput=true,RedirectStandardError=true
            };
            using(var proc=Process.Start(kill)) {
                if(proc!=null)proc.WaitForExit(5000);
            }
        } catch(System.ComponentModel.Win32Exception) { }
        catch(InvalidOperationException) { }
        try { if(!desktop.HasExited)desktop.Kill(); }
        catch(InvalidOperationException) { }
        catch(System.ComponentModel.Win32Exception) { }
    }

    private static bool SafeMatchesPid(Process process,int pid,int session,string app,long started)
    {
        try {
            return process.Id==pid && !process.HasExited && process.SessionId==session &&
                InstalledDesktopMatches(process,app) && process.StartTime.ToUniversalTime().Ticks==started;
        } catch(System.ComponentModel.Win32Exception) { return false; }
        catch(InvalidOperationException) { return false; }
    }

    private static bool SafeIsCandidate(Process process,int session,string app)
    {
        try {
            return !process.HasExited && process.SessionId==session && InstalledDesktopMatches(process,app);
        } catch(System.ComponentModel.Win32Exception) { return false; }
        catch(InvalidOperationException) { return false; }
    }

    internal static async Task PrepareHistorySwitch(string app,string home,Action<string> progress,CancellationToken cancellation=default(CancellationToken))
    {
        cancellation.ThrowIfCancellationRequested();
        int session;
        using(var current=Process.GetCurrentProcess())session=current.SessionId;
        string record=Path.Combine(home,"switchbox-history","desktop.pid");
        long started=0;
        int pid=0;
        if(File.Exists(record)) {
            var fields=File.ReadAllText(record).Split(' ');
            if(fields.Length==2) {
                Int32.TryParse(fields[0],out pid);
                Int64.TryParse(fields[1],out started);
            }
        }
        var processes=new[]{Path.GetFileNameWithoutExtension(app),"ChatGPT","Codex"}
            .Where(name=>!String.IsNullOrEmpty(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany(Process.GetProcessesByName)
            .ToArray();
        try {
            var targets=new List<Process>();
            var recorded=processes.FirstOrDefault(process=>SafeMatchesPid(process,pid,session,app,started));
            if(recorded!=null)targets.Add(recorded);
            var candidates=processes.Where(process=>process!=recorded && SafeIsCandidate(process,session,app)).ToArray();
            if(candidates.Length>0) {
                var matching=await Task.Run(()=>{
                    var hits=new List<Process>();
                    foreach(var candidate in candidates){
                        cancellation.ThrowIfCancellationRequested();
                        if(IsDefaultHistoryWindow(candidate,home))hits.Add(candidate);
                    }
                    return hits;
                },cancellation);
                targets.AddRange(matching);
            }
            if(targets.Count==0)return;

            progress("正在准备让 Codex 正常退出…");
            bool announcedQuit=false;
            foreach(var target in targets) {
                await RequestDesktopQuit(target,cancellation,()=>{
                    if(!announcedQuit){
                        announcedQuit=true;
                        progress("已请求 Codex 退出。取消将停止切换，已发出的退出请求仍可能生效。");
                    }
                });
            }

            // Wait briefly for graceful exit; if Windows Codex minimized to tray or stayed resident, clean up idle process tree.
            Func<bool> allExited=()=>targets.All(p=>{try{return p.HasExited;}catch(InvalidOperationException){return true;}});
            var graceWait=Stopwatch.StartNew();
            while(!allExited() && graceWait.ElapsedMilliseconds<2000) {
                await Task.Delay(150,cancellation);
            }
            if(!allExited()) {
                var busyWait=Stopwatch.StartNew();
                while(await Task.Run(()=>CodexHistorySwitch.IsHistoryBusy(home),cancellation)) {
                    if(busyWait.ElapsedMilliseconds>=8000)
                        throw new CodexSetupException("Codex 正在写入会话，请等当前回复结束后再点切换。");
                    progress("检测到 Codex 正在保存聊天记录，等待写入完成…");
                    await Task.Delay(250,cancellation);
                }
                progress("Codex 仍在后台驻留，正在结束旧进程以便切换…");
                foreach(var target in targets) {
                    cancellation.ThrowIfCancellationRequested();
                    await Task.Run(()=>TerminateDesktopProcessTree(target),cancellation);
                }
            }
            var timer=Stopwatch.StartNew();
            while(timer.ElapsedMilliseconds<8000) {
                if(allExited() && !(await Task.Run(()=>CodexHistorySwitch.IsHistoryBusy(home),cancellation))) {
                    await Task.Run(()=>CleanupLingeringBundledCli(app,session),cancellation);
                    return;
                }
                await Task.Delay(150,cancellation);
            }
            throw new CodexSetupException("Codex 尚未退出。请处理退出提示，或在 Codex 中按 Ctrl+Q，再点切换。");
        } finally {
            foreach(var process in processes)process.Dispose();
        }
    }

    private static bool IsDefaultHistoryWindow(Process process,string home)
    {
        try {using(var query=new System.Management.ManagementObjectSearcher(
            "SELECT CommandLine FROM Win32_Process WHERE ProcessId="+process.Id)) {
            using(var result=query.Get()) {
                foreach(System.Management.ManagementObject entry in result) {
                    using(entry) {
                        var command=entry["CommandLine"] as string;
                        if(String.IsNullOrEmpty(command))return false;
                        // Skip Electron child helper processes (--type=renderer/gpu-process/utility/crashpad-handler).
                        if(System.Text.RegularExpressions.Regex.IsMatch(command,@"(?:^|\s)--type=",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                            return false;
                        return UsesDefaultHistory(command,home,Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex"));
                    }
                }
            }
        }}
        catch(System.Management.ManagementException) {return FallbackDesktopMatch(process);}
        catch(UnauthorizedAccessException) {return FallbackDesktopMatch(process);}
        return FallbackDesktopMatch(process);
    }

    private static bool FallbackDesktopMatch(Process process)
    {
        try {
            return !process.HasExited && DesktopFacts.CodexDesktopProcess((uint)process.Id) && process.MainWindowHandle!=IntPtr.Zero;
        } catch(System.ComponentModel.Win32Exception) {return false;}
        catch(InvalidOperationException) {return false;}
    }

    private static void CleanupLingeringBundledCli(string app,int session)
    {
        string cliPath=BundledCli(app);
        if(String.IsNullOrEmpty(cliPath))return;
        string cliFull=Path.GetFullPath(cliPath);
        Process[] cliProcs;
        try { cliProcs=Process.GetProcessesByName("codex"); }
        catch(SystemException) { return; }
        try {
            var matched=new List<Process>();
            foreach(var proc in cliProcs) {
                try {
                    if(proc.HasExited || proc.SessionId!=session)continue;
                    string modulePath=proc.MainModule.FileName;
                    if(!String.IsNullOrEmpty(modulePath) && String.Equals(Path.GetFullPath(modulePath),cliFull,StringComparison.OrdinalIgnoreCase))
                        matched.Add(proc);
                } catch(System.ComponentModel.Win32Exception) { }
                catch(InvalidOperationException) { }
            }
            if(matched.Count==0)return;
            var wait=Stopwatch.StartNew();
            while(wait.ElapsedMilliseconds<1500) {
                if(matched.All(p=>{try{return p.HasExited;}catch(InvalidOperationException){return true;}}))return;
                Thread.Sleep(100);
            }
            foreach(var proc in matched) {
                try { if(!proc.HasExited)TerminateDesktopProcessTree(proc); }
                catch(InvalidOperationException) { }
            }
        } finally {
            foreach(var proc in cliProcs)proc.Dispose();
        }
    }

    internal static bool UsesDefaultHistory(string command,string home,string defaultHome)
    {
        var userData=System.Text.RegularExpressions.Regex.Match(command,
            @"(?:^|\s)""?--user-data-dir(?:=|\s+)(?:""([^""]+)""|([^""]+?)""(?=\s|$)|(\S+))",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if(!userData.Success)
            return !System.Text.RegularExpressions.Regex.IsMatch(command,@"(?:^|\s)""?--user-data-dir",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase)&&
                String.Equals(Path.GetFullPath(home),Path.GetFullPath(defaultHome),StringComparison.OrdinalIgnoreCase);
        string path=userData.Groups.Cast<System.Text.RegularExpressions.Group>().Skip(1).First(group=>group.Success).Value;
        return Path.IsPathRooted(path)&&new[]{"switchbox-profile.desktop","switchbox-chatgpt.desktop",
            "sub2-team.shared.desktop","switchbox-native.desktop"}.Any(folder=>
                String.Equals(Path.GetFullPath(path),Path.Combine(home,folder),StringComparison.OrdinalIgnoreCase));
    }

    internal static Process StartDesktopProcess(ProcessStartInfo start,string fallbackApp=null)
    {
        try { return Process.Start(start); }
        catch(System.ComponentModel.Win32Exception error) {
            string alternate=null;
            if(!String.IsNullOrEmpty(fallbackApp)&&!String.Equals(start.FileName,fallbackApp,StringComparison.OrdinalIgnoreCase)&&File.Exists(fallbackApp))
                alternate=fallbackApp;
            else if(error.NativeErrorCode==5||error.NativeErrorCode==1920) {
                string alias=DesktopAlias();
                if(!String.IsNullOrEmpty(alias)&&!String.Equals(start.FileName,alias,StringComparison.OrdinalIgnoreCase))alternate=alias;
            }
            if(alternate==null)throw;
            start.FileName=alternate;
            return Process.Start(start);
        }
    }

    internal static void StartHistoryDesktop(ProcessStartInfo start,string home,string fallbackApp=null)
    {
        using(var process=StartDesktopProcess(start,fallbackApp)) {
            if(process==null||process.HasExited)return;
            try {
                Directory.CreateDirectory(Path.Combine(home,"switchbox-history"));
                File.WriteAllText(Path.Combine(home,"switchbox-history","desktop.pid"),
                    process.Id+" "+process.StartTime.ToUniversalTime().Ticks);
            } catch(IOException) { }
            catch(UnauthorizedAccessException) { }
            catch(InvalidOperationException) { }
            catch(System.ComponentModel.Win32Exception) { }
        }
    }

    private static bool InstalledDesktopMatches(Process process,string app)
    {
        if(DesktopFacts.CodexDesktopProcess((uint)process.Id))return true;
        try {return String.Equals(process.MainModule.FileName,app,StringComparison.OrdinalIgnoreCase);}
        catch(System.ComponentModel.Win32Exception) {return false;}
        catch(InvalidOperationException) {return false;}
    }

    internal async Task OpenWithLocalHistory(Action<string> progress,CancellationToken cancellation=default(CancellationToken),Action beginCommit=null,Action saveCatalog=null,string effort=null,bool fast=false)
    {
        await PrepareHistorySwitch(app,home,progress,cancellation);
        cancellation.ThrowIfCancellationRequested();
        progress("正在写入官方格式配置与凭据…");
        await Task.Run(()=> {
            CodexDefaultProfile.ApplyProxyConfigAndAuth(home,key,config=>CodexDefaultProfile.WithSelection(CodexDefaultProfile.Team(config,model,baseUrl,
                remoteCatalog,Path.Combine(home,Provider+".models.json"),fast:fast),model,effort),beginCommit,saveCatalog);
        });
        progress(Brand.CpaOnly?"正在启动 CPA Codex 桌面窗口…":"正在启动团队 Codex 桌面窗口…");
        var start=ProfileDesktopLaunch(app,home);
        StartHistoryDesktop(start,home,app);
        LastOpenedIsolated=false;
    }

    internal void Open(string threadId = null,bool isolated=false,bool resumeWindow=false)
    {
        StartDesktopProcess(DesktopLaunch(threadId,isolated,resumeWindow),app).Dispose();
        LastOpenedIsolated=isolated;
    }

    internal ProcessStartInfo DesktopLaunch(string threadId,bool isolated,bool resumeWindow)
    {
        if (threadId != null) ParseId(threadId);
        if (string.IsNullOrEmpty(cli)) throw new CodexSetupException("未找到可用的 Codex CLI 组件，请更新 Codex 或改用默认团队模式。");
        string runHome=isolated?Path.Combine(home,"sub2-team.clean"):TeamHome;
        EnsureLocalDirectory(runHome);
        string desktopData=Path.Combine(runHome,"sub2-team.desktop");
        EnsureLocalDirectory(desktopData);
        var args=new List<string> {"--user-data-dir="+desktopData};
        if(!resumeWindow)args.Add("codex://threads/"+(threadId??"new"));
        var start=Start(LaunchExecutable(app),args,runHome);
        foreach(string name in new[]{"CODEX_SQLITE_HOME","CODEX_ACCESS_TOKEN","CODEX_API_KEY","OPENAI_API_KEY","OPENAI_BASE_URL","SWITCHBOX_MODEL_KEY"})
            start.EnvironmentVariables.Remove(name);
        start.EnvironmentVariables["CODEX_ELECTRON_USER_DATA_PATH"]=desktopData;
        start.EnvironmentVariables["CODEX_CLI_PATH"]=Application.ExecutablePath;
        start.EnvironmentVariables.Remove("CODEX_APP_RUNTIME_CLI_PATH");
        start.EnvironmentVariables[WrapperCli]=cli;
        start.EnvironmentVariables[WrapperConfig]=json.Serialize(
            overrides.Concat(new[]{"-c","cli_auth_credentials_store="+json.Serialize("ephemeral")}).ToArray());
        return start;
    }

    private static void EnsureLocalDirectory(string path)
    {
        if(Directory.Exists(path) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidOperationException("The Sub2 desktop folder must be local.");
        Directory.CreateDirectory(path);
    }

    internal sealed class Chat
    {
        public string Id;
        internal string RolloutPath, OriginalName, SourceHome;
        internal long LastUpdated;
        public string Title {get;set;}
        public string Updated {get;set;}
        public string ProjectDirectory {get;set;}
        internal bool Matches(string query)
        {
            return Title.IndexOf(query,StringComparison.CurrentCultureIgnoreCase)>=0 ||
                (ProjectDirectory!=null && ProjectDirectory.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0);
        }
        public override string ToString() { return String.IsNullOrEmpty(Updated) ? Title : Title + "    ·    " + Updated; }
    }

    internal List<Chat> Chats()
    {
        return ScanInstalledChats(home,app);
    }

    private static bool HasLocalHistory(string home)
    {
        try {
            return Directory.EnumerateFileSystemEntries(home).Any(path=>{
                string name=Path.GetFileName(path);
                return String.Equals(name,"sessions",StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(name,"archived_sessions",StringComparison.OrdinalIgnoreCase) ||
                    (name.StartsWith("state_",StringComparison.OrdinalIgnoreCase) && name.EndsWith(".sqlite",StringComparison.OrdinalIgnoreCase));
            });
        }
        catch(DirectoryNotFoundException) { return false; }
        catch(UnauthorizedAccessException) {
            throw new CodexSetupException("当前 Windows 权限限制无法读取 Codex 历史目录。请检查目录访问权限，或使用默认团队模式。");
        }
    }

    internal static List<Chat> ScanInstalledChats(string home,string desktop)
    {
        return ScanChatsWithCandidates(home,HistoryCliCandidates(desktop));
    }

    internal static List<Chat> ScanLegacyChats(string personal,string desktop)
    {
        return ScanLegacyChatsWithCandidates(personal,HistoryCliCandidates(desktop).ToArray());
    }

    internal static List<Chat> ScanLegacyChatsWithCandidates(string personal,IEnumerable<string> candidates)
    {
        var homes=new[]{personal,Path.Combine(personal,"sub2-team.v2"),Path.Combine(personal,"sub2-team.clean")};
        return homes.SelectMany(root=>ScanChatsWithCandidates(root,candidates,ReadLegacyChats))
            .GroupBy(chat=>chat.Id,StringComparer.OrdinalIgnoreCase)
            .Select(group=>group.OrderByDescending(chat=>chat.LastUpdated).First())
            .OrderByDescending(chat=>chat.LastUpdated).ToList();
    }

    private static List<Chat> ReadLegacyChats(string home,string cli)
    {
        return ReadChats(home,cli,true);
    }

    private static IEnumerable<string> HistoryCliCandidates(string desktop)
    {
        yield return BundledCli(desktop);
        foreach(string candidate in CodexConnection.FindExecutables())yield return candidate;
        // A newly installed standalone executable may have updated the persisted
        // PATH while the quota assistant was already running.
        foreach(var target in new[]{EnvironmentVariableTarget.User,EnvironmentVariableTarget.Machine}){
            string path=Environment.GetEnvironmentVariable("Path",target);
            foreach(string candidate in CodexConnection.FindExecutables(path))yield return candidate;
        }
    }

    internal static List<Chat> ScanChats(string home,string cli)
    {
        return ScanChatsWithCandidates(home,new[]{cli});
    }

    internal static List<Chat> ScanChatsWithCandidates(string home,IEnumerable<string> candidates,Func<string,string,List<Chat>> scan=null)
    {
        if(!HasLocalHistory(home))return new List<Chat>();
        scan=scan??((root,cli)=>ReadChats(root,cli,false));
        System.ComponentModel.Win32Exception denied=null;
        var tried=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(string candidate in candidates){
            if(String.IsNullOrEmpty(candidate))continue;
            string cli=Path.GetFullPath(candidate);
            if(!tried.Add(cli))continue;
            try {return scan(home,cli);}
            catch(System.ComponentModel.Win32Exception error) {
                if(error.NativeErrorCode==5||error.NativeErrorCode==1920)denied=error;
                // 2/3: the executable disappeared between discovery and launch.
                else if(error.NativeErrorCode!=2&&error.NativeErrorCode!=3)throw;
            }
        }
        if(denied!=null)
            throw new CodexSetupException("当前 Windows 权限限制无法直接启动本机 Codex CLI 扫描历史聊天（系统错误 "+denied.NativeErrorCode+"）。请返回点击「打开团队 Codex」使用默认团队模式，或安装独立 Codex CLI 后再导入历史。");
        throw new CodexSetupException("未检测到可用的 Codex CLI，无法扫描历史聊天。请安装独立 Codex CLI 后重试，或使用默认团队模式。");
    }

    private static List<Chat> ReadChats(string home,string cli,bool includeTeam)
    {
        var start=new ProcessStartInfo(cli,Arguments(new[]{"-c","features.plugins=false","app-server"})) {
            UseShellExecute=false,WorkingDirectory=home
        };
        start.EnvironmentVariables["CODEX_HOME"]=home;
        foreach(string name in new[]{"SUB2_CODEX_API_KEY","CODEX_API_KEY","CODEX_ACCESS_TOKEN","OPENAI_API_KEY","OPENAI_BASE_URL","SWITCHBOX_MODEL_KEY","CODEX_ELECTRON_USER_DATA_PATH","CODEX_CLI_PATH","CODEX_APP_RUNTIME_CLI_PATH"})
            start.EnvironmentVariables.Remove(name);
        if(includeTeam)start.EnvironmentVariables.Remove("CODEX_SQLITE_HOME");
        var serializer=new JavaScriptSerializer { MaxJsonLength=16*1024*1024 };
        return WithServer(start,serializer,call => {
                var chats = new List<Chat>();
                var ids=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (bool archived in new[] { false, true }) {
                    string cursor = null;
                    var seenCursors = new HashSet<string>(StringComparer.Ordinal);
                    int pages = 0;
                    do {
                        if (++pages > 500) break;
                        var page = call("thread/list", new { modelProviders = new string[0], archived, cursor, limit = 50 });
                        foreach (object item in (System.Collections.IEnumerable)page["data"]) {
                            var thread = (Dictionary<string, object>)item;
                            string provider = Value(thread, "modelProvider");
                            string id = Value(thread, "id");
                            Guid parsed;
                            if ((!includeTeam && provider == Provider) || !Guid.TryParseExact(id,"D",out parsed) || !ids.Add(id)) continue;
                            string title = Value(thread,"name") ?? Value(thread,"preview") ?? "未命名聊天";
                            title = title.Replace("\r"," ").Replace("\n"," ");
                            if (title.Length > 100) title = title.Substring(0,100) + "…";
                            object updated;
                            long seconds;
                            if(!thread.TryGetValue("updatedAt",out updated) ||
                               !Int64.TryParse(Convert.ToString(updated,System.Globalization.CultureInfo.InvariantCulture),out seconds) ||
                               seconds<0 || seconds>253402300799L)seconds=0;
                            chats.Add(new Chat { Id=id, Title=title, LastUpdated=seconds,
                                RolloutPath=Value(thread,"path"), OriginalName=Value(thread,"name"), SourceHome=home,
                                Updated=seconds==0?null:DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime.ToString("MM-dd HH:mm"),
                                ProjectDirectory=Value(thread,"cwd") });
                        }
                        cursor = Value(page,"nextCursor");
                    } while (!String.IsNullOrEmpty(cursor) && seenCursors.Add(cursor));
                }
                return chats.OrderByDescending(chat=>chat.LastUpdated).ToList();
        });
    }

    private sealed class RequestRefused : InvalidOperationException
    {
        internal RequestRefused(string method) : base("Codex refused " + method + ".") {}
    }

    internal sealed class ImportResult
    {
        internal readonly List<Chat> Failed=new List<Chat>();
        internal readonly HashSet<string> FailureReasons=new HashSet<string>();
        internal string First;
        internal int Created,Existing;
    }

    internal ImportResult Import(IList<Chat> chats,IProgress<int> progress)
    {
        EnsureLocalDirectory(TeamHome);
        using(var rollouts=new RolloutReader(TeamHome))return ImportRollouts(chats,progress,rollouts);
    }

    private ImportResult ImportRollouts(IList<Chat> chats,IProgress<int> progress,RolloutReader rollouts)
    {
        CopyTeamProfile();
        var result=new ImportResult();
        var existing=WithServer(TeamHome,call => {
            var found=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var selectedIds=new HashSet<string>(chats.Select(chat=>chat.Id),StringComparer.OrdinalIgnoreCase);
            foreach(bool archived in new[]{false,true}) {
                string cursor=null;
                var seenCursors=new HashSet<string>(StringComparer.Ordinal);
                int pages=0;
                do {
                    if(++pages>500)break;
                    var page=call("thread/list",new { modelProviders=new[]{Provider}, archived, cursor, limit=50 });
                    foreach(Dictionary<string,object> thread in (System.Collections.IEnumerable)page["data"]) {
                        string parent=Value(thread,"forkedFromId"), id=Value(thread,"id");
                        if(selectedIds.Contains(id)) { found[id]=id; continue; }
                        if(String.IsNullOrEmpty(parent)) {
                            var path=Value(thread,"path");
                            if(!String.IsNullOrEmpty(path) && File.Exists(path)) {
                                try { parent=Value(RolloutMetadata(rollouts.PlainPath(path)).Item2,"forked_from_id"); }
                                catch(RequestRefused) { }
                                catch(IOException) { }
                            }
                        }
                        if(!String.IsNullOrEmpty(parent) && !found.ContainsKey(parent))found.Add(parent,id);
                    }
                    cursor=Value(page,"nextCursor");
                } while(!String.IsNullOrEmpty(cursor) && seenCursors.Add(cursor));
            }
            return found;
        });
        var imported=new List<Tuple<Chat,string,bool,bool>>();
        int done=0;
            foreach(var chat in chats) {
                try {
                    ParseId(chat.Id);
                    string sourceHome=chat.SourceHome??home;
                    string rollout=chat.RolloutPath;
                    if(!Path.IsPathRooted(rollout) || !File.Exists(rollout))
                        rollout=FindRolloutPath(sourceHome,chat.Id);
                    if(!Path.IsPathRooted(rollout) || !File.Exists(rollout))
                        throw new FileNotFoundException("Codex history session was not found.");
                    rollout=rollouts.PlainPath(rollout);
                    string target;
                    bool reused=existing.TryGetValue(chat.Id,out target);
                    target=target??chat.Id;
                    var prior=FindRolloutPath(TeamHome,target);
                    bool migrate;
                    if(prior==null) migrate=TransferSession(chat.Id,rollout,sourceHome,rollouts);
                    else migrate=RestoreImportedHistory(prior,rollout);
                    imported.Add(Tuple.Create(chat,target,reused||prior!=null,migrate));
                } catch(FileNotFoundException) {
                    result.Failed.Add(chat);
                    result.FailureReasons.Add("找不到原聊天文件或其关联历史。");
                } catch(IOException) {
                    result.Failed.Add(chat);
                    result.FailureReasons.Add("无法读写聊天文件，请检查目录权限或文件是否被占用。");
                } catch(RequestRefused) {
                    result.Failed.Add(chat);
                    result.FailureReasons.Add("原聊天格式或关联历史不完整。");
                } catch(UnauthorizedAccessException) {
                    result.Failed.Add(chat);
                    result.FailureReasons.Add("没有权限访问聊天文件。");
                } finally {
                    if(progress!=null)progress.Report(++done);
                }
            }
        var indexed=new List<Tuple<Chat,string,bool,bool>>();
        if(imported.Count>0)WithServer(TeamHome,call => {
            foreach(var item in imported) {
                try {
                    IndexChat(call,item.Item2,item.Item1.OriginalName??item.Item1.Title);
                    indexed.Add(item);
                } catch(RequestRefused) {
                    result.Failed.Add(item.Item1);
                    result.FailureReasons.Add("Codex 无法登记聊天索引。");
                }
            }
            return true;
        });
        var migrations=indexed.Where(item=>item.Item4).Select(item=>item.Item2).ToArray();
        var failedMigrations=new HashSet<string>();
        if(migrations.Length>0) {
            try { MigrateImportedHistory(migrations); }
            catch(RequestRefused) {
                foreach(string id in migrations) {
                    try { MigrateImportedHistory(new[]{id}); }
                    catch(RequestRefused) { failedMigrations.Add(id); }
                }
            }
        }
        foreach(var item in indexed) {
            if(failedMigrations.Contains(item.Item2)) {
                result.Failed.Add(item.Item1);
                result.FailureReasons.Add("Codex 无法重建旧消息索引，请检查桌面版本。");
                continue;
            }
            if(item.Item3)result.Existing++; else result.Created++;
            if(result.First==null)result.First=item.Item2;
        }
        return result;
    }

    private string TeamHome { get { return Path.Combine(home,"sub2-team.v2"); } }

    private bool RestoreImportedHistory(string path,string source)
    {
        if(path.EndsWith(".jsonl.zst",StringComparison.OrdinalIgnoreCase))return false;
        var staged=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            if(MaterializeImportedHistory(path,source,staged,copyLegacy:false)) {
                File.Replace(staged,path,null);
                return true;
            }
            return RolloutMetadata(path).Item2.ContainsKey("switchbox_migration_pending");
        } finally { File.Delete(staged); }
    }

    private static void IndexChat(Func<string,object,Dictionary<string,object>> call,string threadId,string name)
    {
        call("thread/name/set",new {threadId,name=String.IsNullOrWhiteSpace(name)?"未命名聊天":name});
    }

    private void CopyTeamProfile()
    {
        foreach(string file in new[]{Path.Combine(home,Provider+".config.toml"),Path.Combine(home,Provider+".models.json")})
            if(File.Exists(file))File.Copy(file,Path.Combine(TeamHome,Path.GetFileName(file)),true);
    }

    internal static string FindRolloutPath(string directory,string id,bool historyReference=false)
    {
        foreach(string name in new[]{"sessions","archived_sessions"}) {
            string root=Path.Combine(directory,name);
            if(!Directory.Exists(root))continue;
            // Reverted histories use rollout-<timestamp>-<thread id>_<rollout id>.jsonl.
            var match=Directory.EnumerateFiles(root,"rollout-*"+id+"*.jsonl*",SearchOption.AllDirectories)
                .Select(path=>new { Path=path, Name=RolloutName(path), Parsed=ParseRolloutIds(path) })
                .Where(file=>file.Parsed!=null && String.Equals(
                    historyReference?file.Parsed.Item2:file.Parsed.Item1,
                    id,StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(file=>file.Name,StringComparer.OrdinalIgnoreCase)
                .ThenBy(file=>file.Path.EndsWith(".zst",StringComparison.OrdinalIgnoreCase))
                .Select(file=>file.Path).FirstOrDefault();
            if(match!=null)return match;
        }
        return null;
    }

    internal static Tuple<string,string> ParseRolloutIds(string path)
    {
        string stem=RolloutName(path);
        if(stem==null)return null;
        string body=stem.Substring("rollout-".Length);
        if(body.Length>=73 && body[body.Length-RolloutIdLength-1]=='_') {
            string right=body.Substring(body.Length-RolloutIdLength);
            string leftPart=body.Substring(0,body.Length-RolloutIdLength-1);
            if(leftPart.Length>=RolloutIdLength+1 && leftPart[leftPart.Length-RolloutIdLength-1]=='-') {
                string left=leftPart.Substring(leftPart.Length-RolloutIdLength);
                Guid g1,g2;
                if(Guid.TryParseExact(left,"D",out g1)&&Guid.TryParseExact(right,"D",out g2))
                    return Tuple.Create(left,right);
            }
        }
        if(body.Length>=RolloutIdLength+1 && body[body.Length-RolloutIdLength-1]=='-') {
            string single=body.Substring(body.Length-RolloutIdLength);
            Guid g;
            if(Guid.TryParseExact(single,"D",out g))return Tuple.Create(single,single);
        }
        return null;
    }

    internal static string RolloutName(string path)
    {
        string name=Path.GetFileName(path);
        if(name.EndsWith(".jsonl.zst",StringComparison.OrdinalIgnoreCase))name=name.Substring(0,name.Length-4);
        if(!name.EndsWith(".jsonl",StringComparison.OrdinalIgnoreCase))return null;
        string stem=name.Substring(0,name.Length-6);
        if(!stem.StartsWith("rollout-",StringComparison.Ordinal))return null;
        string body=stem.Substring("rollout-".Length);
        Guid parsed;
        if(body.Length>=73 && body[body.Length-RolloutIdLength-1]=='_') {
            string right=body.Substring(body.Length-RolloutIdLength);
            string leftPart=body.Substring(0,body.Length-RolloutIdLength-1);
            if(leftPart.Length>=RolloutIdLength+1 && leftPart[leftPart.Length-RolloutIdLength-1]=='-' &&
               Guid.TryParseExact(leftPart.Substring(leftPart.Length-RolloutIdLength),"D",out parsed) &&
               Guid.TryParseExact(right,"D",out parsed))
                return stem;
            return null;
        }
        if(body.Length>=RolloutIdLength+1 && body[body.Length-RolloutIdLength-1]=='-' &&
           Guid.TryParseExact(body.Substring(body.Length-RolloutIdLength),"D",out parsed))
            return stem;
        return null;
    }

    private string LastUsedModel(string rollout)
    {
        string model=null;
        using(var stream=new FileStream(rollout,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
        using(var reader=new StreamReader(stream,Encoding.UTF8)) {
            string line;
            while((line=reader.ReadLine())!=null) {
                if(line.IndexOf("\"turn_context\"",StringComparison.Ordinal)<0)continue;
                Dictionary<string,object> entry;
                try { entry=json.Deserialize<Dictionary<string,object>>(line); }
                catch(ArgumentException) { continue; }
                catch(InvalidOperationException) { continue; }
                object payload;
                if(entry!=null && Value(entry,"type")=="turn_context" && entry.TryGetValue("payload",out payload)
                   && payload is Dictionary<string,object>)
                    model=Value((Dictionary<string,object>)payload,"model")??model;
            }
        }
        return model;
    }

    private Tuple<Dictionary<string,object>,Dictionary<string,object>> RolloutMetadata(string path)
    {
        using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
        using(var reader=new StreamReader(stream,Encoding.UTF8)) {
            Dictionary<string,object> entry;
            try { entry=json.Deserialize<Dictionary<string,object>>(reader.ReadLine()??""); }
            catch(ArgumentException) { throw new RequestRefused("session metadata"); }
            catch(InvalidOperationException) { throw new RequestRefused("session metadata"); }
            object payload;
            if(entry==null || Value(entry,"type")!="session_meta" || !entry.TryGetValue("payload",out payload) ||
               !(payload is Dictionary<string,object>)) throw new RequestRefused("session metadata");
            return Tuple.Create(entry,(Dictionary<string,object>)payload);
        }
    }

    private bool TransferSession(string id,string source,string sourceHome,RolloutReader rollouts)
    {
        var metadata=RolloutMetadata(source);
        var payload=metadata.Item2;
        if(!String.Equals(Value(payload,"id")??Value(payload,"session_id"),id,StringComparison.OrdinalIgnoreCase))
            throw new RequestRefused("session identity");
        bool migrate=Value(payload,"history_mode")=="paginated" || payload.ContainsKey("history_base");
        payload["model_provider"]=Provider;
        payload["account_scoped"]=false;
        payload.Remove("history_mode");
        if(migrate)payload["switchbox_migration_pending"]=true;
        var original=new Dictionary<string,object>(payload);
        payload.Remove("history_base");
        var stamp=DateTime.UtcNow;
        bool isArchived=source.Split(new[]{Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar},StringSplitOptions.RemoveEmptyEntries)
            .Any(segment=>String.Equals(segment,"archived_sessions",StringComparison.OrdinalIgnoreCase));
        var folder=isArchived
            ? Path.Combine(TeamHome,"archived_sessions")
            : Path.Combine(TeamHome,"sessions",stamp.ToString("yyyy"),stamp.ToString("MM"),stamp.ToString("dd"));
        Directory.CreateDirectory(folder);
        var rolloutName=RolloutName(source);
        var parsedIds=ParseRolloutIds(source);
        string targetName;
        if(rolloutName!=null && parsedIds!=null && rolloutName.Length>=73 && rolloutName[rolloutName.Length-RolloutIdLength-1]=='_') {
            targetName=rolloutName.Substring(0,rolloutName.Length-RolloutIdLength-1)+".jsonl";
        } else {
            targetName=rolloutName==null?Path.GetFileName(source):rolloutName+".jsonl";
        }
        var target=Path.Combine(folder,targetName);
        var staged=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            using(var writer=new StreamWriter(staged,false,new UTF8Encoding(false))) {
                writer.WriteLine(json.Serialize(metadata.Item1));
                WriteInheritedHistory(writer,source,sourceHome,original,new HashSet<string>(StringComparer.OrdinalIgnoreCase),Int64.MaxValue,rollouts);
            }
            File.Move(staged,target);
        } finally { File.Delete(staged); }
        return migrate;
    }

    private void WriteInheritedHistory(StreamWriter writer,string path,string sourceHome,Dictionary<string,object> payload,HashSet<string> chain,long end,RolloutReader rollouts)
    {
        if(!chain.Add(path) || chain.Count>64)throw new RequestRefused("history ancestry");
        object value;
        long inherited=0;
        if(payload.TryGetValue("history_base",out value)) {
            var parent=value as Dictionary<string,object>;
            if(parent==null)throw new RequestRefused("history ancestry");
            var id=Value(parent,"thread_id");
            Guid parsed;
            if(!Guid.TryParseExact(id,"D",out parsed))throw new RequestRefused("history ancestry");
            var source=FindRolloutPath(sourceHome,id,historyReference:true);
            if(source==null)throw new FileNotFoundException("Codex parent session was not found.");
            source=rollouts.PlainPath(source);
            object ordinal;
            if(!parent.TryGetValue("end_ordinal_exclusive",out ordinal) ||
               !Int64.TryParse(Convert.ToString(ordinal,System.Globalization.CultureInfo.InvariantCulture),out inherited) || inherited<=0)
                throw new RequestRefused("history ancestry");
            WriteInheritedHistory(writer,source,sourceHome,RolloutMetadata(source).Item2,chain,Math.Min(end,inherited),rollouts);
        }
        using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
        using(var reader=new StreamReader(stream,Encoding.UTF8)) {
            reader.ReadLine();
            for(long ordinal=Math.Max(1,inherited);ordinal<end;ordinal++) {
                var line=reader.ReadLine();
                if(line==null) {
                    if(end!=Int64.MaxValue)throw new RequestRefused("truncated history");
                    break;
                }
                if(line.IndexOf("\"thread_settings_applied\"",StringComparison.Ordinal)>=0) {
                    Dictionary<string,object> entry=null;
                    try { entry=json.Deserialize<Dictionary<string,object>>(line); }
                    catch(ArgumentException) { }
                    catch(InvalidOperationException) { }
                    object raw;
                    var evt=entry!=null && Value(entry,"type")=="event_msg" && entry.TryGetValue("payload",out raw)
                        ? raw as Dictionary<string,object> : null;
                    if(evt!=null && Value(evt,"type")=="thread_settings_applied" && evt.ContainsKey("thread_settings")) {
                        var settings=evt["thread_settings"] as Dictionary<string,object>;
                        if(settings!=null) { settings["model_provider_id"]=Provider; line=json.Serialize(entry); }
                    }
                }
                writer.WriteLine(line);
            }
        }
        chain.Remove(path);
    }

    private bool MaterializeImportedHistory(string fork,string parent,string destination,bool copyLegacy=true)
    {
        using(var reader=new StreamReader(fork,Encoding.UTF8)) {
            var session=RolloutMetadata(fork);
            var metadata=session.Item1;
            var payload=session.Item2;
            reader.ReadLine();
            if(!payload.Remove("history_base")) {
                if(copyLegacy)File.Copy(fork,destination);
                return false;
            }
            payload.Remove("history_mode");
            payload["switchbox_migration_pending"]=true;
            string originalModel=LastUsedModel(parent);
            long inherited=Convert.ToInt64(payload["forked_from_ordinal_exclusive"]);
            using(var writer=new StreamWriter(destination,false,new UTF8Encoding(false)))
            using(var source=new StreamReader(parent,Encoding.UTF8)) {
                writer.WriteLine(json.Serialize(metadata));
                source.ReadLine();
                for(long ordinal=1;ordinal<inherited;ordinal++) {
                    string entry=source.ReadLine();
                    if(entry==null)throw new RequestRefused("import history");
                    writer.WriteLine(entry);
                }
                string line;
                bool hasTeamTurn=false;
                while((line=reader.ReadLine())!=null) {
                    if(line.IndexOf("\"turn_context\"",StringComparison.Ordinal)>=0)hasTeamTurn=true;
                    if(!hasTeamTurn && originalModel!=null && line.IndexOf("\"thread_settings_applied\"",StringComparison.Ordinal)>=0) {
                        var entry=json.Deserialize<Dictionary<string,object>>(line);
                        var evt=entry["payload"] as Dictionary<string,object>;
                        if(evt!=null && Value(evt,"type")=="thread_settings_applied") {
                            var settings=evt["thread_settings"] as Dictionary<string,object>;
                            if(settings!=null) {
                                settings["model"]=originalModel;
                                var collaboration=settings.ContainsKey("collaboration_mode")?settings["collaboration_mode"] as Dictionary<string,object>:null;
                                var config=collaboration!=null && collaboration.ContainsKey("settings")?collaboration["settings"] as Dictionary<string,object>:null;
                                if(config!=null)config["model"]=originalModel;
                                line=json.Serialize(entry);
                            }
                        }
                    }
                    writer.WriteLine(line);
                }
            }
            return true;
        }
    }

    private void MigrateImportedHistory(IEnumerable<string> ids)
    {
        var start=Start(cli,overrides.Concat(new[]{"migrate-rollouts","--apply"}).Concat(ids.SelectMany(id=>new[]{"--thread",id})),TeamHome);
        start.EnvironmentVariables.Remove("CODEX_SQLITE_HOME");
        start.CreateNoWindow=true;
        start.RedirectStandardOutput=true;
        start.RedirectStandardError=true;
        using(var process=Process.Start(start)) {
            var stdout=process.StandardOutput.ReadToEndAsync();
            var stderr=process.StandardError.ReadToEndAsync();
            if(!process.WaitForExit(30000)) {
                process.Kill();
                throw new RequestRefused("migrate-rollouts");
            }
            Task.WaitAll(stdout,stderr);
            if(process.ExitCode!=0)throw new RequestRefused("migrate-rollouts");
        }
    }

    private static string Value(Dictionary<string, object> record, string name)
    {
        object value;
        return record.TryGetValue(name,out value) ? value as string : null;
    }

    private static void ParseId(string value)
    {
        Guid id;
        if (!Guid.TryParseExact(value,"D",out id)) throw new InvalidOperationException("Invalid Codex chat ID.");
    }

    private T WithServer<T>(string runHome,Func<Func<string,object,Dictionary<string,object>>,T> run)
    {
        var args = overrides.Concat(new[] {"-c","features.plugins=false","-c","cli_auth_credentials_store=\"ephemeral\"","app-server"});
        var start=Start(cli,args,runHome);
        foreach(string name in new[]{"CODEX_SQLITE_HOME","CODEX_ACCESS_TOKEN","CODEX_API_KEY","OPENAI_API_KEY","OPENAI_BASE_URL","SWITCHBOX_MODEL_KEY"})
            start.EnvironmentVariables.Remove(name);
        return WithServer(start,json,run);
    }

    private static T WithServer<T>(ProcessStartInfo start,JavaScriptSerializer json,
        Func<Func<string,object,Dictionary<string,object>>,T> run)
    {
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        start.CreateNoWindow = true;
        using (var proc = Process.Start(start)) {
            proc.ErrorDataReceived += delegate {};
            proc.BeginErrorReadLine();
            var input = ProtocolInput(proc);
            Action<string> send = line => {
                var data = Encoding.UTF8.GetBytes(line+"\n");
                input.Write(data,0,data.Length);
                input.Flush();
            };
            int request = 0;
            Func<string,object,Dictionary<string,object>> call = (method, parameters) => {
                int id = ++request;
                send(json.Serialize(new { id, method, @params=parameters }));
                var deadline = Stopwatch.StartNew();
                while (deadline.ElapsedMilliseconds < 15000) {
                    var line = proc.StandardOutput.ReadLineAsync();
                    if (!line.Wait(Math.Max(0,15000 - (int)deadline.ElapsedMilliseconds)) || line.Result == null) break;
                    string rawLine = line.Result.Trim();
                    if (rawLine.Length == 0) continue;
                    Dictionary<string, object> message;
                    try { message = json.DeserializeObject(rawLine) as Dictionary<string, object>; }
                    catch (ArgumentException) { continue; }
                    catch (InvalidOperationException) { continue; }
                    if (message == null) continue;
                    object value;
                    if (!message.TryGetValue("id",out value) || !Object.Equals(value,id)) continue;
                    if (!message.TryGetValue("result",out value)) throw new RequestRefused(method);
                    return (Dictionary<string, object>)value;
                }
                throw new InvalidOperationException("Codex did not answer " + method + ".");
            };
            try {
                call("initialize", new { clientInfo=new { name="sub2_windows_assistant", version="1.0" },
                    capabilities=new { experimentalApi=true } });
                send("{\"method\":\"initialized\"}");
                return run(call);
            } finally {
                input.Close();
                if (!proc.WaitForExit(2000)) { proc.Kill(); proc.WaitForExit(); }
            }
        }
    }
}
