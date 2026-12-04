using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed class CodexDesktop
{
    private const string Provider = "sub2-team";
    private const string WrapperCli = "SUB2_DESKTOP_REAL_CLI";
    private const string WrapperConfig = "SUB2_DESKTOP_CONFIG_OVERRIDES";
    private readonly string home, cli, app, key;
    private readonly string[] overrides;
    private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };

    internal CodexDesktop(string home, string cli, string app, string key, string model, string baseUrl)
    {
        this.home = Path.GetFullPath(home);
        this.cli = Path.GetFullPath(cli);
        this.app = Path.GetFullPath(app);
        this.key = key;
        if (!File.Exists(this.app)) throw new FileNotFoundException("Codex Desktop is not installed.");
        overrides = new[] {
            "model_provider=" + json.Serialize(Provider), "model=" + json.Serialize(model),
            "model_catalog_json=" + json.Serialize(Path.Combine(this.home, Provider + ".models.json")),
            "model_providers.sub2-team.name=\"Switchbox Team\"",
            "model_providers.sub2-team.base_url=" + json.Serialize(baseUrl),
            "model_providers.sub2-team.env_key=\"SUB2_CODEX_API_KEY\"",
            "model_providers.sub2-team.wire_api=\"responses\"", "model_providers.sub2-team.supports_websockets=false",
            "model_providers.sub2-team.requires_openai_auth=false"
        }.SelectMany(value => new[] { "-c", value }).ToArray();
    }

    internal static string AdjacentDesktop(string cli)
    {
        var directory = Directory.GetParent(Path.GetDirectoryName(cli));
        if (directory == null || !String.Equals(directory.Name,"app",StringComparison.OrdinalIgnoreCase)) return null;
        var candidate = Path.Combine(directory.FullName, "ChatGPT.exe");
        return File.Exists(candidate) ? candidate : null;
    }

    // Quote arguments for Windows CommandLineToArgvW, including a backslash before a closing quote.
    private static string Arguments(IEnumerable<string> values)
    {
        return String.Join(" ", values.Select(value => "\"" +
            System.Text.RegularExpressions.Regex.Replace(value, @"(\\*)(""|$)", match =>
                match.Groups[1].Value + match.Groups[1].Value + (match.Groups[2].Length == 0 ? "" : "\\\"")) + "\""));
    }

    private ProcessStartInfo Start(string exe, IEnumerable<string> args)
    {
        var start = new ProcessStartInfo(exe, Arguments(args)) { UseShellExecute=false, WorkingDirectory=home };
        start.EnvironmentVariables["CODEX_HOME"] = home;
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
        var start=new ProcessStartInfo(app) {UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(app)};
        start.EnvironmentVariables["CODEX_HOME"]=personalHome;
        start.EnvironmentVariables.Remove("SUB2_CODEX_API_KEY");
        if(start.EnvironmentVariables.ContainsKey(WrapperConfig)) {
            start.EnvironmentVariables.Remove("CODEX_CLI_PATH");
            start.EnvironmentVariables.Remove("CODEX_APP_RUNTIME_CLI_PATH");
            start.EnvironmentVariables.Remove("CODEX_ELECTRON_USER_DATA_PATH");
        }
        start.EnvironmentVariables.Remove(WrapperCli);
        start.EnvironmentVariables.Remove(WrapperConfig);
        return start;
    }

    internal bool? LastOpenedIsolated {get;private set;}

    internal void Open(string threadId = null,bool isolated=false,bool resumeWindow=false)
    {
        Process.Start(DesktopLaunch(threadId,isolated,resumeWindow)).Dispose();
        LastOpenedIsolated=isolated;
    }

    internal ProcessStartInfo DesktopLaunch(string threadId,bool isolated,bool resumeWindow)
    {
        if (threadId != null) ParseId(threadId);
        if (isolated && threadId!=null)throw new InvalidOperationException("A local history copy cannot open in the separate workspace.");
        string runHome=isolated?Path.Combine(home,"sub2-team.clean"):home;
        if (isolated) EnsureLocalDirectory(runHome);
        string desktopData=Path.Combine(runHome,"sub2-team.desktop");
        EnsureLocalDirectory(desktopData);
        var args=new List<string> {"--user-data-dir="+desktopData};
        if(!resumeWindow)args.Add("codex://threads/"+(threadId??"new"));
        var start=Start(app,args);
        if(isolated) {
            start.WorkingDirectory=runHome;
            start.EnvironmentVariables["CODEX_HOME"]=runHome;
            start.EnvironmentVariables.Remove("CODEX_SQLITE_HOME");
        }
        start.EnvironmentVariables.Remove("CODEX_ACCESS_TOKEN");
        start.EnvironmentVariables.Remove("OPENAI_API_KEY");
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
        return WithServer(call => {
            var chats = new List<Chat>();
            foreach (bool archived in new[] { false, true }) {
                string cursor = null;
                do {
                    var page = call("thread/list", new { modelProviders = new string[0], archived, cursor, limit = 50 });
                    foreach (object item in (System.Collections.IEnumerable)page["data"]) {
                        var thread = (Dictionary<string, object>)item;
                        string provider = Value(thread, "modelProvider");
                        string id = Value(thread, "id");
                        Guid parsed;
                        if (provider == Provider || !Guid.TryParseExact(id,"D",out parsed)) continue;
                        string title = Value(thread,"name") ?? Value(thread,"preview") ?? "未命名聊天";
                        title = title.Replace("\r"," ").Replace("\n"," ");
                        if (title.Length > 100) title = title.Substring(0,100) + "…";
                        object updated;
                        long seconds;
                        string timestamp=thread.TryGetValue("updatedAt",out updated) &&
                            Int64.TryParse(Convert.ToString(updated,System.Globalization.CultureInfo.InvariantCulture),out seconds) &&
                            seconds > 0 && seconds <= 253402300799L
                            ? DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime.ToString("MM-dd HH:mm") : null;
                        chats.Add(new Chat { Id=id, Title=title, Updated=timestamp, ProjectDirectory=Value(thread,"cwd") });
                    }
                    cursor = Value(page,"nextCursor");
                } while (!String.IsNullOrEmpty(cursor));
            }
            return chats;
        }, false);
    }

    private sealed class RequestRefused : InvalidOperationException
    {
        internal RequestRefused(string method) : base("Codex refused " + method + ".") {}
    }

    internal sealed class ImportResult
    {
        internal readonly List<Chat> Failed=new List<Chat>();
        internal string First;
        internal int Created,Existing;
    }

    internal ImportResult Import(IList<Chat> chats,IProgress<int> progress)
    {
        return WithServer(call => {
            var result=new ImportResult();
            var existing=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var requested=new HashSet<string>(chats.Select(chat=>chat.Id),StringComparer.OrdinalIgnoreCase);
            foreach(bool archived in new[]{false,true}) {
                if(existing.Count==requested.Count)break;
                string cursor=null;
                do {
                    var page=call("thread/list",new { modelProviders=new[]{Provider}, archived, cursor, limit=50 });
                    foreach(Dictionary<string,object> thread in (System.Collections.IEnumerable)page["data"]) {
                        string target=Value(thread,"id"), parent=Value(thread,"forkedFromId");
                        Guid parsed;
                        if(!Guid.TryParseExact(target,"D",out parsed))continue;
                        if(String.IsNullOrEmpty(parent)) {
                            try {
                                var read=call("thread/read",new {threadId=target,includeTurns=false});
                                parent=Value((Dictionary<string,object>)read["thread"],"forkedFromId");
                            } catch(RequestRefused) { continue; }
                        }
                        if(!String.IsNullOrEmpty(parent) && requested.Contains(parent) && !existing.ContainsKey(parent))
                            existing.Add(parent,target);
                        if(existing.Count==requested.Count)break;
                    }
                    cursor=Value(page,"nextCursor");
                } while(existing.Count<requested.Count && !String.IsNullOrEmpty(cursor));
            }
            int done=0;
            foreach(var chat in chats) {
                try {
                    ParseId(chat.Id);
                    string target;
                    if(existing.TryGetValue(chat.Id,out target))result.Existing++;
                    else {
                        var reply=call("thread/fork",new { threadId=chat.Id,modelProvider=Provider,excludeTurns=true });
                        var thread=(Dictionary<string,object>)reply["thread"];
                        target=Value(thread,"id");
                        ParseId(target);
                        if(String.Equals(target,chat.Id,StringComparison.OrdinalIgnoreCase) || Value(thread,"modelProvider")!=Provider)
                            throw new InvalidOperationException("Codex did not create a new Sub2 chat.");
                        call("thread/name/set",new { threadId=target,name="Switchbox 续聊 · "+chat.Title });
                        existing.Add(chat.Id,target);
                        result.Created++;
                    }
                    if(result.First==null)result.First=target;
                } catch(RequestRefused) {
                    result.Failed.Add(chat);
                }
                if(progress!=null)progress.Report(++done);
            }
            return result;
        },true);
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

    private T WithServer<T>(Func<Func<string,object,Dictionary<string,object>>,T> run, bool configure)
    {
        var args = (configure ? overrides : new string[0]).Concat(new[] {"-c","features.plugins=false","app-server"});
        var start = Start(cli,args);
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
                    var message = json.Deserialize<Dictionary<string, object>>(line.Result);
                    object value;
                    if (!message.TryGetValue("id",out value) || !Object.Equals(value,id)) continue;
                    if (!message.TryGetValue("result",out value)) throw new RequestRefused(method);
                    return (Dictionary<string, object>)value;
                }
                throw new InvalidOperationException("Codex did not answer " + method + ".");
            };
            try {
                call("initialize", new { clientInfo=new { name="sub2_windows_assistant", version="1.0" } });
                send("{\"method\":\"initialized\"}");
                return run(call);
            } finally {
                input.Close();
                if (!proc.WaitForExit(2000)) { proc.Kill(); proc.WaitForExit(); }
            }
        }
    }
}
