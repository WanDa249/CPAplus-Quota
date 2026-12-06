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

    internal static string InstalledDesktop()
    {
        string powershell=Path.Combine(Environment.SystemDirectory,
            "WindowsPowerShell","v1.0","powershell.exe");
        var start=new ProcessStartInfo(powershell,
            "-NoLogo -NoProfile -NonInteractive -Command \"[Console]::OutputEncoding=[Text.Encoding]::UTF8; (Get-AppxPackage -Name OpenAI.Codex).InstallLocation\"") {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, StandardOutputEncoding=Encoding.UTF8
        };
        try {
            using(var process=Process.Start(start)) {
                var output=process.StandardOutput.ReadToEndAsync();
                if(!process.WaitForExit(6000)) {
                    process.Kill();
                    return null;
                }
                if(process.ExitCode!=0)return null;
                return output.GetAwaiter().GetResult().Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)
                    .Where(Path.IsPathRooted).Select(path=>Path.Combine(path,"app","ChatGPT.exe"))
                    .FirstOrDefault(File.Exists);
            }
        } catch(System.ComponentModel.Win32Exception) { return null; }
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
        if(threadId!=null && !isolated) {
            WithServer(TeamHome,call => {
                var thread=(Dictionary<string,object>)call("thread/read",
                    new {threadId,includeTurns=false})["thread"];
                PublishImportedChat(call,threadId,Value(thread,"name")??Value(thread,"preview"));
                return true;
            });
        }
        Process.Start(DesktopLaunch(threadId,isolated,resumeWindow)).Dispose();
        LastOpenedIsolated=isolated;
    }

    internal ProcessStartInfo DesktopLaunch(string threadId,bool isolated,bool resumeWindow)
    {
        if (threadId != null) ParseId(threadId);
        string runHome=isolated?Path.Combine(home,"sub2-team.clean"):TeamHome;
        EnsureLocalDirectory(runHome);
        string desktopData=Path.Combine(runHome,"sub2-team.desktop");
        EnsureLocalDirectory(desktopData);
        var args=new List<string> {"--user-data-dir="+desktopData};
        if(!resumeWindow)args.Add("codex://threads/"+(threadId??"new"));
        var start=Start(app,args,runHome);
        start.EnvironmentVariables.Remove("CODEX_SQLITE_HOME");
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
        internal string RolloutPath, OriginalName;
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
        return ScanChats(home,cli);
    }

    internal static List<Chat> ScanChats(string home,string cli)
    {
        if(!Directory.Exists(home))return new List<Chat>();
        var start=new ProcessStartInfo(cli,Arguments(new[]{"-c","features.plugins=false","app-server"})) {
            UseShellExecute=false,WorkingDirectory=home
        };
        start.EnvironmentVariables["CODEX_HOME"]=home;
        start.EnvironmentVariables.Remove("SUB2_CODEX_API_KEY");
        var serializer=new JavaScriptSerializer { MaxJsonLength=16*1024*1024 };
        return WithServer(start,serializer,call => {
            var chats = new List<Chat>();
            var ids=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (bool archived in new[] { false, true }) {
                string cursor = null;
                do {
                    var page = call("thread/list", new { modelProviders = new string[0], archived, cursor, limit = 50 });
                    foreach (object item in (System.Collections.IEnumerable)page["data"]) {
                        var thread = (Dictionary<string, object>)item;
                        string provider = Value(thread, "modelProvider");
                        string id = Value(thread, "id");
                        Guid parsed;
                        if (provider == Provider || !Guid.TryParseExact(id,"D",out parsed) || !ids.Add(id)) continue;
                        string title = Value(thread,"name") ?? Value(thread,"preview") ?? "未命名聊天";
                        title = title.Replace("\r"," ").Replace("\n"," ");
                        if (title.Length > 100) title = title.Substring(0,100) + "…";
                        object updated;
                        long seconds;
                        if(!thread.TryGetValue("updatedAt",out updated) ||
                           !Int64.TryParse(Convert.ToString(updated,System.Globalization.CultureInfo.InvariantCulture),out seconds) ||
                           seconds<0 || seconds>253402300799L)seconds=0;
                        chats.Add(new Chat { Id=id, Title=title, LastUpdated=seconds,
                            RolloutPath=Value(thread,"path"), OriginalName=Value(thread,"name"),
                            Updated=seconds==0?null:DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime.ToString("MM-dd HH:mm"),
                            ProjectDirectory=Value(thread,"cwd") });
                    }
                    cursor = Value(page,"nextCursor");
                } while (!String.IsNullOrEmpty(cursor));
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
        internal readonly HashSet<string> UnavailableModels=new HashSet<string>(StringComparer.Ordinal);
        internal string First;
        internal int Created,Existing;
    }

    internal ImportResult Import(IList<Chat> chats,IProgress<int> progress)
    {
        EnsureLocalDirectory(TeamHome);
        CopyTeamProfile();
        var result=new ImportResult();
        var catalog=json.Deserialize<CodexConnection.Manifest>(
            File.ReadAllText(Path.Combine(home,Provider+".models.json")));
        var available=new HashSet<string>(catalog.models.Where(model=>model!=null &&
            (model.visibility==null||model.visibility=="list")).Select(model=>model.slug),StringComparer.Ordinal);
        var existing=WithServer(TeamHome,call => {
            var found=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(bool archived in new[]{false,true}) {
                string cursor=null;
                do {
                    var page=call("thread/list",new { modelProviders=new[]{Provider}, archived, cursor, limit=50 });
                    foreach(Dictionary<string,object> thread in (System.Collections.IEnumerable)page["data"]) {
                        string parent=Value(thread,"forkedFromId"), id=Value(thread,"id");
                        if(String.IsNullOrEmpty(parent)) {
                            try {
                                var read=call("thread/read",new {threadId=id,includeTurns=false});
                                parent=Value((Dictionary<string,object>)read["thread"],"forkedFromId");
                            } catch(RequestRefused) { }
                        }
                        if(!String.IsNullOrEmpty(parent) && !found.ContainsKey(parent))found.Add(parent,id);
                    }
                    cursor=Value(page,"nextCursor");
                } while(!String.IsNullOrEmpty(cursor));
            }
            return found;
        });
        var imported=new Dictionary<Chat,string>();
        int done=0;
            foreach(var chat in chats) {
                try {
                    ParseId(chat.Id);
                    string rollout=chat.RolloutPath;
                    if(!Path.IsPathRooted(rollout) || !File.Exists(rollout))
                        rollout=FindRolloutPath(home,chat.Id);
                    if(!Path.IsPathRooted(rollout) || !File.Exists(rollout))
                        throw new FileNotFoundException("Codex history session was not found.");
                    string originalModel=LastUsedModel(rollout);
                    if(originalModel!=null && !available.Contains(originalModel)) {
                        result.UnavailableModels.Add(originalModel);
                        result.Failed.Add(chat);
                        continue;
                    }
                    string target;
                    bool reused=existing.TryGetValue(chat.Id,out target);
                    if(!reused) {
                        target=ForkInStaging(chat,rollout,originalModel);
                        existing.Add(chat.Id,target);
                    } else {
                        RestoreImportedHistory(target,rollout,chat.OriginalName??chat.Title,originalModel);
                    }
                    imported[chat]=target;
                    if(reused)result.Existing++; else result.Created++;
                    if(result.First==null)result.First=target;
                } catch(RequestRefused) {
                    result.Failed.Add(chat);
                } catch(FileNotFoundException) {
                    result.Failed.Add(chat);
                } finally {
                    if(progress!=null)progress.Report(++done);
                }
            }
        if(imported.Count>0)WithServer(TeamHome,call => {
            foreach(var item in imported)
                PublishImportedChat(call,item.Value,item.Key.OriginalName??item.Key.Title);
            return true;
        });
        return result;
    }

    private string TeamHome { get { return Path.Combine(home,"sub2-team.v2"); } }

    private void RestoreImportedHistory(string id,string source,string title,string model)
    {
        var path=FindRolloutPath(TeamHome,id);
        if(path==null)throw new FileNotFoundException("The imported chat was not found.");
        var staged=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            if(MaterializeImportedHistory(path,source,staged,copyLegacy:false)) {
                File.Replace(staged,path,null);
                WithServer(TeamHome,call => {
                    PublishImportedChat(call,id,title,LastUsedModel(path)??model);
                    return true;
                });
            }
            // Also retries an interrupted migration after the rollout has already been replaced.
            MigrateImportedHistory(id);
        } finally { File.Delete(staged); }
    }

    private static void PublishImportedChat(Func<string,object,Dictionary<string,object>> call,string threadId,string name,string model=null)
    {
        // Desktop's recent chats use the state database, which does not discover copied rollouts by itself.
        call("thread/resume",new {threadId,model,excludeTurns=true});
        call("thread/name/set",new {threadId,name=String.IsNullOrWhiteSpace(name)?"未命名聊天":name});
    }

    private void CopyTeamProfile()
    {
        foreach(string file in new[]{Path.Combine(home,Provider+".config.toml"),Path.Combine(home,Provider+".models.json")})
            if(File.Exists(file))File.Copy(file,Path.Combine(TeamHome,Path.GetFileName(file)),true);
    }

    private static string FindRolloutPath(string directory,string id)
    {
        foreach(string name in new[]{"sessions","archived_sessions"}) {
            string root=Path.Combine(directory,name);
            if(!Directory.Exists(root))continue;
            var file=Directory.EnumerateFiles(root,"rollout-*-"+id+".jsonl",SearchOption.AllDirectories).FirstOrDefault();
            if(file!=null)return file;
        }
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

    private string ForkInStaging(Chat chat,string source,string model)
    {
        string staging=Path.Combine(TeamHome,"import-"+Guid.NewGuid().ToString("N"));
        string archive=Path.Combine(staging,"sessions","import");
        Directory.CreateDirectory(archive);
        try {
            string input=Path.Combine(archive,Path.GetFileName(source));
            File.Copy(source,input);
            var thread=WithServer(staging,call => (Dictionary<string,object>)call("thread/fork",
                new { threadId=chat.Id,path=input,model,modelProvider=Provider,excludeTurns=true })["thread"]);
            string id=Value(thread,"id");
            ParseId(id);
            if(String.Equals(id,chat.Id,StringComparison.OrdinalIgnoreCase) || Value(thread,"modelProvider")!=Provider)
                throw new InvalidOperationException("Codex did not create an isolated team chat.");
            string sessions=Path.Combine(staging,"sessions")+Path.DirectorySeparatorChar;
            string output=FindRolloutPath(staging,id);
            if(output==null || !output.StartsWith(sessions,StringComparison.OrdinalIgnoreCase))
                throw new FileNotFoundException("Codex did not persist the imported team chat.");
            var folder=Path.Combine(TeamHome,"sessions",Path.GetDirectoryName(output.Substring(sessions.Length)));
            Directory.CreateDirectory(folder);
            string target=Path.Combine(folder,Path.GetFileName(output));
            // Publish the complete rollout before Codex indexes its metadata.
            string prepared=Path.Combine(staging,"imported.jsonl");
            bool migrate=MaterializeImportedHistory(output,input,prepared);
            File.Move(prepared,target);
            if(migrate) {
                WithServer(TeamHome,call => {
                    PublishImportedChat(call,id,chat.OriginalName??chat.Title);
                    return true;
                });
                MigrateImportedHistory(id);
            }
            return id;
        } finally {
            Directory.Delete(staging,true);
        }
    }

    private bool MaterializeImportedHistory(string fork,string parent,string destination,bool copyLegacy=true)
    {
        using(var reader=new StreamReader(fork,Encoding.UTF8)) {
            var metadata=json.Deserialize<Dictionary<string,object>>(reader.ReadLine());
            var payload=(Dictionary<string,object>)metadata["payload"];
            if(!payload.Remove("history_base")) {
                if(copyLegacy)File.Copy(fork,destination);
                return false;
            }
            payload.Remove("history_mode");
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
                while((line=reader.ReadLine())!=null)writer.WriteLine(line);
            }
            return true;
        }
    }

    private void MigrateImportedHistory(string id)
    {
        var start=Start(cli,overrides.Concat(new[]{"migrate-rollouts","--apply","--thread",id}),TeamHome);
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
        start.EnvironmentVariables.Remove("CODEX_SQLITE_HOME");
        start.EnvironmentVariables.Remove("CODEX_ACCESS_TOKEN");
        start.EnvironmentVariables.Remove("OPENAI_API_KEY");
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
                    var message = json.Deserialize<Dictionary<string, object>>(line.Result);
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
