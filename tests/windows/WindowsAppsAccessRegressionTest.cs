using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

internal static class WindowsAppsAccessRegressionTest
{
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception("ASSERT FAILED: " + message);
    }

    public static int Main(string[] args)
    {
        if(args.Length>0){
            try {return MockAppServer();}
            catch(Exception failure){
                File.WriteAllText("mock-app-server-failure.txt",failure.GetType().Name+": "+failure.Message);
                return 1;
            }
        }
        string tempRoot = Path.Combine(Path.GetTempPath(), "switchbox-win10-msix-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            // 1. Real OS Win32=5 (Access Denied) on ReadVersion -> ReadVersionOrFallback recovers in desktop mode
            string deniedTarget = Path.Combine(tempRoot, "denied-dir");
            Directory.CreateDirectory(deniedTarget);
            bool sawRaw5 = false;
            try { CodexConnection.ReadVersion(deniedTarget); }
            catch (Win32Exception ex) { sawRaw5 = ex.NativeErrorCode == 5; }
            Assert(sawRaw5, "Expected raw ReadVersion on directory to throw real Win32=5");

            bool usedFallback;
            string fallbackVer = CodexConnection.ReadVersionOrFallback(deniedTarget, true, out usedFallback);
            Assert(usedFallback, "Desktop mode must fall back on Win32=5");
            Assert(fallbackVer == CodexConnection.FallbackClientVersion, "Unexpected fallback version: " + fallbackVer);

            // CLI mode (allowFallback=false) must NOT swallow Win32=5
            bool cliRethrew5 = false;
            try { CodexConnection.ReadVersionOrFallback(deniedTarget, false, out usedFallback); }
            catch (Win32Exception ex) { cliRethrew5 = ex.NativeErrorCode == 5; }
            Assert(cliRethrew5, "CLI mode must rethrow Win32=5");

            // Missing cli (null) in desktop mode falls back; unrelated missing file (Win32=2) must NOT be swallowed
            string nullVer = CodexConnection.ReadVersionOrFallback(null, true, out usedFallback);
            Assert(usedFallback && nullVer == CodexConnection.FallbackClientVersion, "Null cli in desktop mode should use fallback version");
            bool missingRethrew = false;
            try { CodexConnection.ReadVersionOrFallback(Path.Combine(tempRoot, "does-not-exist.exe"), true, out usedFallback); }
            catch (Win32Exception ex) { missingRethrew = ex.NativeErrorCode == 2; }
            Assert(missingRethrew, "Win32=2 (file not found) must not be swallowed");

            // 2. DesktopAlias prefers OpenAI.Codex_2p2nqsd0c76g0\chatgpt-desktop.exe over root alias
            string fakeLocalAppData = Path.Combine(tempRoot, "LocalAppData");
            string rootAliasDir = Path.Combine(fakeLocalAppData, "Microsoft", "WindowsApps");
            string scopedAliasDir = Path.Combine(rootAliasDir, "OpenAI.Codex_2p2nqsd0c76g0");
            Directory.CreateDirectory(scopedAliasDir);
            string rootAlias = Path.Combine(rootAliasDir, "chatgpt-desktop.exe");
            string scopedAlias = Path.Combine(scopedAliasDir, "chatgpt-desktop.exe");
            File.WriteAllText(rootAlias, "");
            Assert(string.Equals(CodexDesktop.DesktopAlias(fakeLocalAppData), rootAlias, StringComparison.OrdinalIgnoreCase),
                "Should find root chatgpt-desktop.exe when scoped alias absent");
            File.WriteAllText(scopedAlias, "");
            Assert(string.Equals(CodexDesktop.DesktopAlias(fakeLocalAppData), scopedAlias, StringComparison.OrdinalIgnoreCase),
                "Should prefer package-family-scoped chatgpt-desktop.exe");

            // 3. LaunchExecutable maps WindowsApps OpenAI.Codex image to AppExecutionAlias, leaves non-WindowsApps paths untouched
            string fakeWinAppsImage = @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1212.4238.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe";
            Assert(DesktopFacts.IsInstalledCodexImage(fakeWinAppsImage, @"C:\Program Files\WindowsApps"),
                "IsInstalledCodexImage must recognize OpenAI.Codex 26.1212.4238.0");
            Assert(string.Equals(CodexDesktop.LaunchExecutable(fakeWinAppsImage, true, scopedAlias), scopedAlias, StringComparison.OrdinalIgnoreCase),
                "WindowsApps image must launch via AppExecutionAlias");
            string localExe = Path.Combine(tempRoot, "ChatGPT.exe");
            File.WriteAllText(localExe, "stub");
            Assert(string.Equals(CodexDesktop.LaunchExecutable(localExe, false, scopedAlias), localExe, StringComparison.OrdinalIgnoreCase),
                "Non-WindowsApps image must keep original path");

            // 4. ProfileDesktopLaunch sets WorkingDirectory to user home (never WindowsApps)
            string freshHome = Path.Combine(tempRoot, "fresh-codex-home");
            var launch = CodexDesktop.ProfileDesktopLaunch(localExe, freshHome);
            Assert(string.Equals(launch.WorkingDirectory, freshHome, StringComparison.OrdinalIgnoreCase),
                "WorkingDirectory must be freshHome, got: " + launch.WorkingDirectory);
            Assert(launch.EnvironmentVariables["CODEX_HOME"] == freshHome, "CODEX_HOME mismatch");

            // 5. StartDesktopProcess recovers from real Win32=5 by falling back to fallbackApp
            string cmdExe = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            var fallbackPsi = new ProcessStartInfo(deniedTarget, "/c exit 0") {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = freshHome
            };
            using (var proc = CodexDesktop.StartDesktopProcess(fallbackPsi, cmdExe))
            {
                Assert(proc != null, "Fallback process must start");
                Assert(proc.WaitForExit(5000) && proc.ExitCode == 0, "Fallback process must exit cleanly");
            }

            // 6. Fresh never-logged-in ~/.codex (non-existent dir, cli=null) writes valid team config.toml cleanly
            string brandNewHome = Path.Combine(tempRoot, "never-used-codex");
            Assert(!Directory.Exists(brandNewHome), "brandNewHome must not exist yet");
            Assert(CodexDesktop.ScanChats(brandNewHome, null).Count == 0, "ScanChats must handle non-existent home & null cli");
            var desktop = new CodexDesktop(brandNewHome, null, localExe, "sk-test-synthetic-0000000000000000",
                "gpt-5.4", "https://sub2.ecanda.top/v1", false);
            Assert(desktop != null, "CodexDesktop must allow null cli for default local-history mode");

            CodexDefaultProfile.ApplyProxyConfigAndAuth(brandNewHome, "sk-test-synthetic-0000000000000000", cfg =>
                CodexDefaultProfile.Team(cfg, "gpt-5.4", "https://sub2.ecanda.top/v1", false,
                    Path.Combine(brandNewHome, "sub2-team.models.json")));
            string written = File.ReadAllText(Path.Combine(brandNewHome, "config.toml"));
            Assert(written.Contains("model_provider = \"openai\""), "Missing official model_provider = openai");
            Assert(written.Contains("openai_base_url = \"https://sub2.ecanda.top/v1\""), "Missing openai_base_url");
            Assert(written.Contains("cli_auth_credentials_store = \"file\""), "Missing cli_auth_credentials_store = file");
            Assert(written.Contains("model_catalog_json = "), "Missing model_catalog_json");
            Assert(File.Exists(Path.Combine(brandNewHome, "auth.json")), "Missing Cockpit auth.json");

            // 7. ScanChats on empty existing home with restricted CLI (Win32=5) returns empty cleanly;
            //    with sessions/ present, converts Win32=5 into actionable CodexSetupException.
            string emptyExistingHome = Path.Combine(tempRoot, "empty-existing-codex");
            Directory.CreateDirectory(emptyExistingHome);
            Assert(CodexDesktop.ScanChats(emptyExistingHome, deniedTarget).Count == 0,
                "ScanChats on empty existing home must return empty without spawning restricted CLI");
            Directory.CreateDirectory(Path.Combine(emptyExistingHome, "sessions"));
            bool sawSetupGuidance = false;
            try { CodexDesktop.ScanChats(emptyExistingHome, deniedTarget); }
            catch (CodexSetupException ex) { sawSetupGuidance = ex.Message.Contains("默认团队模式") && ex.Message.Contains("5"); }
            Assert(sawSetupGuidance, "ScanChats with history and Win32=5 CLI must throw actionable CodexSetupException");

            bool missingCli=false;
            try { CodexDesktop.ScanChats(emptyExistingHome,null); }
            catch(CodexSetupException ex) { missingCli=ex.Message.Contains("未检测到可用的 Codex CLI"); }
            Assert(missingCli,"A directory with history and no CLI must report the missing CLI");
            var standalone=System.Reflection.Assembly.GetExecutingAssembly().Location;
            var actual=CodexDesktop.ScanChatsWithCandidates(emptyExistingHome,new[]{deniedTarget,standalone});
            Assert(actual.Count==1&&actual[0].Title=="Synthetic history","Real Win32=5 must fall back to a separate CLI with app-server");

            var seen=new List<string>();
            var missing=Path.Combine(tempRoot,"disappeared.exe");
            var fallback=CodexDesktop.ScanChatsWithCandidates(emptyExistingHome,
                new[]{deniedTarget,deniedTarget.ToUpperInvariant(),missing,standalone},(home,path)=>{
                    seen.Add(path);
                    if(path==deniedTarget)throw new Win32Exception(1920);
                    if(path==missing)throw new Win32Exception(2);
                    return new List<CodexDesktop.Chat>();
                });
            Assert(seen.Count==3&&seen[2]==standalone&&fallback.Count==0,
                "Win32=1920 must try distinct candidates, skip a vanished CLI, and accept a successful empty scan");
            bool retainedDenial=false;
            try {
                CodexDesktop.ScanChatsWithCandidates(emptyExistingHome,new[]{deniedTarget,missing},(home,path)=>{
                    throw new Win32Exception(path==deniedTarget?1920:2);
                });
            } catch(CodexSetupException ex) { retainedDenial=ex.Message.Contains("权限限制")&&ex.Message.Contains("1920"); }
            Assert(retainedDenial,"Keep permission guidance when the only alternate disappears");
            bool unexpectedPreserved=false;
            try {
                CodexDesktop.ScanChatsWithCandidates(emptyExistingHome,new[]{deniedTarget,standalone},(home,path)=>{
                    throw new Win32Exception(193);
                });
            } catch(Win32Exception ex) { unexpectedPreserved=ex.NativeErrorCode==193; }
            Assert(unexpectedPreserved,"Unexpected launch failures must not be presented as missing history");

            // 8. Fractional-second / timezone rollout filenames and archived_sessions matching
            string rolloutRoot = Path.Combine(Path.GetTempPath(), "rm-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            string archivedDir = Path.Combine(rolloutRoot, "archived_sessions");
            Directory.CreateDirectory(archivedDir);
            try {
                string fracId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
                string fracFile = Path.Combine(archivedDir, "rollout-2026-12-20T10-00-00.123Z-" + fracId + ".jsonl");
                File.WriteAllText(fracFile, "{}");
                Assert(string.Equals(CodexDesktop.FindRolloutPath(rolloutRoot, fracId), fracFile, StringComparison.OrdinalIgnoreCase),
                    "FindRolloutPath must match fractional-second timestamp rollout in archived_sessions");
                string forkId = "12345678-1234-1234-1234-1234567890ab";
                string forkFile = Path.Combine(archivedDir, "rollout-2026-12-20T10-00-00.123Z-" + fracId + "_" + forkId + ".jsonl.zst");
                File.WriteAllText(forkFile, "");
                Assert(string.Equals(CodexDesktop.FindRolloutPath(rolloutRoot, forkId, historyReference: true), forkFile, StringComparison.OrdinalIgnoreCase),
                    "FindRolloutPath must match historyReference UUID on fractional-second forked .jsonl.zst");
            } finally {
                try { Directory.Delete(rolloutRoot, true); } catch { }
            }

            Console.WriteLine("PASS_WINDOWSAPPS_ACCESS_REGRESSION_TESTS (14/14)");
            return 0;
        }
        catch(Exception failure)
        {
            Console.Error.WriteLine(failure.GetType().Name+": "+failure.Message);
            Console.Error.WriteLine(failure.StackTrace);
            string mockFailure=Path.Combine(tempRoot,"empty-existing-codex","mock-app-server-failure.txt");
            if(File.Exists(mockFailure))Console.Error.WriteLine(File.ReadAllText(mockFailure));
            return 1;
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
        }
    }

    private static int MockAppServer()
    {
        Console.InputEncoding=new UTF8Encoding(false);
        Console.OutputEncoding=new UTF8Encoding(false);
        Assert(String.Equals(Environment.GetEnvironmentVariable("CODEX_HOME"),Environment.CurrentDirectory,
            StringComparison.OrdinalIgnoreCase),"Expected isolated Codex home");
        Assert(Environment.GetEnvironmentVariable("SUB2_CODEX_API_KEY")==null,"The history scanner must not pass the team key");
        Assert(Environment.GetEnvironmentVariable("OPENAI_API_KEY")==null,"The history scanner must not pass OPENAI_API_KEY");
        var json=new JavaScriptSerializer();
        string line;
        while((line=Console.ReadLine())!=null){
            line=line.TrimStart('\uFEFF');
            if(String.IsNullOrWhiteSpace(line))continue;
            var request=json.Deserialize<Dictionary<string,object>>(line);
            if(!request.ContainsKey("id"))continue;
            // Emit non-JSON diagnostic noise and a repeating nextCursor to verify WithServer and ReadChats guards.
            if((string)request["method"]=="thread/list") {
                Console.WriteLine("WARN diagnostic noise line");
                Console.WriteLine("");
                Console.WriteLine("[]");
            }
            object result=(string)request["method"]=="thread/list"
                ? (object)new {data=new[]{new {id="11111111-2222-3333-4444-555555555555",name="Synthetic history",modelProvider="test"}},nextCursor="repeat-cursor"}
                : new {};
            Console.WriteLine(json.Serialize(new {id=request["id"],result}));
        }
        return 0;
    }
}
