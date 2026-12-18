using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

internal static class CodexLegacyRegressionTest
{
    private const string Parent = "11111111-1111-4111-8111-111111111111";
    private const string Child = "22222222-2222-4222-8222-222222222222";
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    private static void Check(bool yes, string label)
    {
        if (!yes) throw new InvalidOperationException(label);
        Console.WriteLine("PASS " + label);
    }

    private static IEnumerable<string> Rollouts(string home)
    {
        var sessions = Path.Combine(home, "sessions");
        return Directory.Exists(sessions) ? Directory.GetFiles(sessions, "rollout-*.jsonl", SearchOption.AllDirectories) : new string[0];
    }

    private static void LocalServer(string home)
    {
        var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        string line;
        while ((line = input.ReadLine()) != null)
        {
            line = line.TrimStart('\uFEFF');
            if (String.IsNullOrWhiteSpace(line)) continue;
            var request = Json.Deserialize<Dictionary<string,object>>(line);
            if (!request.ContainsKey("id")) continue;
            string method = (string)request["method"];
            object result = new {};
            if (method == "thread/list")
            {
                var parameters = (Dictionary<string,object>)request["params"];
                var threads = Rollouts(home).Select(path => {
                    var entry = Json.Deserialize<Dictionary<string,object>>(File.ReadLines(path).First());
                    var payload = (Dictionary<string,object>)entry["payload"];
                    return new {id=payload["id"], modelProvider=payload["model_provider"], name=payload["id"], path};
                }).ToArray();
                result = new {data=(bool)parameters["archived"] ? threads.Take(0).ToArray() : threads};
            }
            else if (method == "thread/name/set")
            {
                File.AppendAllText(Path.Combine(home, "fixture-index"), line + Environment.NewLine);
            }
            else if (method != "initialize") throw new InvalidOperationException(method);
            Console.WriteLine(Json.Serialize(new {id=request["id"], result}));
        }
    }

    private static string WriteRollout(string folder, string id, string text, bool fork)
    {
        string path = Path.Combine(folder, "rollout-2026-12-17T12-00-00-" + id + ".jsonl");
        var data = new Dictionary<string,object> {{"id",id}, {"model_provider","sub2-team"}};
        if (fork) data["history_base"] = new {thread_id=Parent,end_ordinal_exclusive=2};
        File.WriteAllLines(path, new[] {Json.Serialize(new {type="session_meta",payload=data}), text});
        return path;
    }

    private static void Verify(string fixture)
    {
        string personal = Path.Combine(fixture,"personal");
        string legacyTeam = Path.Combine(personal,"sub2-team.v2");
        string sessions = Path.Combine(legacyTeam,"sessions");
        Directory.CreateDirectory(sessions);
        string parent = WriteRollout(sessions, Parent, "{\"type\":\"event_msg\",\"payload\":\"fixture parent\"}", false);
        string child = WriteRollout(sessions, Child, "{\"type\":\"event_msg\",\"payload\":\"fixture child\"}", true);
        string originalChild = File.ReadAllText(child);
        string originalParent = File.ReadAllText(parent);
        string personalConfig = Path.Combine(personal,"config.toml");
        File.WriteAllText(personalConfig,"fixture original configuration");

        string managed = Path.Combine(fixture,"managed");
        string executable = typeof(CodexLegacyRegressionTest).Assembly.Location;
        var desktop = new CodexDesktop(managed, executable, executable, "fixture-key", "fixture-model", "https://example.invalid/v1");
        var found = CodexDesktop.ScanLegacyChatsWithCandidates(personal,new[]{executable});
        Check(found.Count==2 && found.All(chat=>chat.SourceHome==legacyTeam),"legacy team profiles are discoverable via the local CLI protocol");
        var selected = new[]{found.Single(chat=>chat.Id==Child)};
        var result = desktop.Import(selected,null);
        Check(result.Created==1 && result.First==Child && result.Failed.Count==0,"only the explicitly selected legacy chat is imported");
        string team = Path.Combine(managed,"sub2-team.v2");
        var copied = Rollouts(team).Single();
        string history = File.ReadAllText(copied);
        Check(history.Contains("fixture parent") && history.Contains("fixture child") && !history.Contains("history_base"),
            "paginated ancestry is read from the selected legacy home and materialized");
        Check(File.ReadAllText(Path.Combine(team,"fixture-index")).Contains(Child) &&
              File.ReadAllText(Path.Combine(team,"fixture-migration")).Contains(Child),
            "import goes through the thread index and rollout migration subprocesses");
        var repeated = desktop.Import(selected,null);
        Check(repeated.Existing==1 && repeated.Created==0 && Rollouts(team).Count()==1,"retry reuses the prior import");
        Check(File.ReadAllText(child)==originalChild && File.ReadAllText(parent)==originalParent &&
              File.ReadAllText(personalConfig)=="fixture original configuration","import never changes the source rollouts or personal configuration");

        string journal = Path.Combine(personal,"switchbox-history","pending");
        Directory.CreateDirectory(journal);
        File.WriteAllText(Path.Combine(journal,"manifest.json"),Json.Serialize(new[]{new[]{child},new string[0]}));
        File.WriteAllText(Path.Combine(journal,"0.old"),originalChild);
        File.WriteAllText(Path.Combine(journal,"config.old"),File.ReadAllText(personalConfig));
        File.WriteAllText(Path.Combine(journal,"config.next"),"fixture partial configuration");
        File.WriteAllText(personalConfig,"fixture partial configuration");
        File.WriteAllText(child,"fixture partial rollout");
        CodexHistorySwitch.RecoverPending(personal);
        Check(!CodexConnection.HasPendingHistory(personal) && File.ReadAllText(personalConfig)=="fixture original configuration" &&
              File.ReadAllText(child)==originalChild,"pending legacy transaction restores config and rollout from its journal");
        CodexHistorySwitch.RecoverPending(personal);
        Check(File.ReadAllText(copied)==history && File.ReadAllText(parent)==originalParent,"repeat recovery leaves managed import and unrelated history intact");
    }

    public static int Main(string[] args)
    {
        try
        {
            if (args.Contains("app-server")) LocalServer(Environment.GetEnvironmentVariable("CODEX_HOME"));
            else if (args.Contains("migrate-rollouts"))
                File.AppendAllText(Path.Combine(Environment.GetEnvironmentVariable("CODEX_HOME"),"fixture-migration"),String.Join(" ",args));
            else if (args.Length==1) Verify(args[0]);
            else return 2;
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error.ToString()); return 1; }
    }
}
