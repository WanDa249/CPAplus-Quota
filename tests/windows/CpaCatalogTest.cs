using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static class CpaCatalogTest
{
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    private const string Astra = "gpt-6.3-astra";
    private const string Data = "{\"data\":[{\"id\":\"gpt-6.3-astra\"},{\"id\":\"gpt-6.2-sol\"},{\"id\":\"gpt-6-luna\"}]}";
    private sealed class Reply : HttpMessageHandler
    {
        internal string Body;
        internal int Attempts;
        internal Action<int> OnSend;
        internal System.Net.HttpStatusCode Status=System.Net.HttpStatusCode.OK;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Check(request.Headers.Contains("X-CPA-Model-Capabilities"),"Request explicit server limits");
            Check(request.Headers.Authorization!=null && request.Headers.Authorization.Scheme=="Bearer", "Catalog request is authenticated");
            Attempts++;
            if(OnSend!=null)OnSend(Attempts);
            return Task.FromResult(new HttpResponseMessage(Status) {Content=new StringContent(Body)});
        }
    }
    private static string Sync(CodexConnection conn,string body)
    {
        return Fetch(conn,new Reply {Body=body},CancellationToken.None);
    }
    private static string Fetch(CodexConnection conn,Reply reply,CancellationToken cancellation)
    {
        return conn.RefreshAsync("sk-test-synthetic-0000000000000000","0.180.0",reply,cancellation).GetAwaiter().GetResult();
    }
    private sealed class Route : HttpMessageHandler
    {
        internal int Calls;
        internal Exception Failure;
        internal int Status=200;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)
        {
            Calls++;
            Check(req.Headers.Authorization.Parameter=="synthetic-transport-key", "Keep request auth on the same origin");
            if(Failure!=null)throw Failure;
            string body="{\"accounts\":[]}";
            if(req.RequestUri.AbsolutePath=="/v1/models") {
                Check(req.Headers.Contains("X-CPA-Model-Capabilities") && req.RequestUri.Query.Contains("client_version="),"Keep catalog headers and query");
                body=Data;
            }
            return Task.FromResult(new HttpResponseMessage((System.Net.HttpStatusCode)Status){Content=new StringContent(body)});
        }
    }
    private static void TestChannels(string home)
    {
        const string key="synthetic-transport-key", origin="https://route.example.invalid";
        var primary=new Route {Failure=new TaskCanceledException()}; var native=new Route();
        using(var quota=new QuotaApi(primary,origin,native)) {
            Check(quota.ReadAsync(key,CancellationToken.None).GetAwaiter().GetResult().accounts.Count==0 && primary.Calls==1 && native.Calls==1,"Read quotas over alternate channel");
            Check(quota.LastRead.Contains("WinHTTP") && quota.LastRead.Contains("超时") && !quota.LastRead.Contains(key),"Safe route diagnostics");
            var independent=new Route();
            using(var other=new QuotaApi(independent,"https://elsewhere.example.invalid",new Route())) {
                other.ReadAsync(key,CancellationToken.None).GetAwaiter().GetResult();
                Check(independent.Calls==1,"Preference must not transfer across origins");
            }
            string trace="";
            var catalog=new CodexConnection(home,origin){CatalogProgress=s=>trace+=s};
            var model=catalog.FetchCatalogAsync(key,"0.180.0",new Route{Failure=new HttpRequestException()},CancellationToken.None,null,new Route()).GetAwaiter().GetResult();
            Check(model==Astra && trace.Contains("WinHTTP") && !trace.Contains(".NET") && !trace.Contains(key),"Reuse quota success for model list");
            primary.Failure=null; native.Failure=new HttpRequestException("synthetic-transport-key");
            quota.ReadAsync(key,CancellationToken.None).GetAwaiter().GetResult();
            Check(native.Calls==2 && primary.Calls==2 && !quota.LastRead.Contains(key),"Recover back to .NET without logging exception text");
            primary.Failure=new HttpRequestException();
            try {quota.RefreshAsync(key,"account",CancellationToken.None).GetAwaiter().GetResult(); throw new Exception("POST failure expected");} catch(HttpRequestException) {}
            try {quota.SelectAccountAsync(key,null,CancellationToken.None).GetAwaiter().GetResult(); throw new Exception("PUT failure expected");} catch(HttpRequestException) {}
            Check(primary.Calls==4 && native.Calls==2,"Never replay POST/PUT");
        }
        foreach(int status in new[]{302,401,403,429,503}) {
            var denied=new Route {Status=status}; var other=new Route();
            using(var quota=new QuotaApi(denied,origin,other)) {
                try {quota.ReadAsync(key,CancellationToken.None).GetAwaiter().GetResult();throw new Exception("HTTP failure expected");}
                catch(QuotaAuthException) {Check(status==401 || status==403,"Auth errors preserved");}
                catch(HttpRequestException) {Check(status!=401 && status!=403,"Auth errors not masked");}
                Check(denied.Calls==1 && other.Calls==0,"Never retry HTTP status "+status);
            }
        }
        var failure=new Route {Failure=new HttpRequestException(key)};
        var timeout=new Route {Failure=new TaskCanceledException()};
        using(var quota=new QuotaApi(failure,origin,timeout)) {
            try {quota.ReadAsync(key,CancellationToken.None).GetAwaiter().GetResult();throw new Exception("Timeout expected");} catch(OperationCanceledException) {}
            Check(failure.Calls==1 && timeout.Calls==1 && quota.LastRead.Contains(".NET") && quota.LastRead.Contains("WinHTTP") && !quota.LastRead.Contains(key),"Both channels failed, stop safely");
        }
        var tls=new Route {Failure=new HttpRequestException("certificate",new System.Security.Authentication.AuthenticationException())};
        var unused=new Route();
        using(var quota=new QuotaApi(tls,origin,unused)) {
            try {quota.ReadAsync(key,CancellationToken.None).GetAwaiter().GetResult();throw new Exception("TLS failure expected");} catch(HttpRequestException) {}
            Check(unused.Calls==0,"Never switch on failed certificate validation");
        }
    }
    public static void Main()
    {
        string home = Path.Combine(Path.GetTempPath(), "cpa-catalog-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(home);
        try {
            string networkHome=Directory.CreateDirectory(Path.Combine(home,"transport")).FullName;
            TestChannels(networkHome);
            string model, json, cache=Path.Combine(home,"models_cache.json");
            CodexConnection.NormalizeCatalog(Data, cache, out model, out json);
            var serializer=new JavaScriptSerializer();
            var models=serializer.Deserialize<CodexConnection.Manifest>(json).models;
            Check(model==Astra && string.Join(",",models.Select(m=>m.supported_reasoning_levels.Last().effort))=="persistent,ultra,max", "No-cache profiles must distinguish Astra/Sol/Luna");
            Check(models[0].use_responses_lite==true && models[0].supports_reasoning_effort_updates==true && models[1].context_window==500000,"No-cache wire format and model context");
            string manifest="{\"models\":[{\"slug\":\"gpt-6.3-astra\"},{\"slug\":\"gpt-6.2-sol\"},{\"slug\":\"gpt-6-luna\"}]}";
            string fromManifest;
            CodexConnection.NormalizeCatalog(manifest,cache,out model,out fromManifest);
            Check(json==fromManifest,"Both shapes must produce the same catalog");
            const string origin="https://cpa.example.invalid";
            var conn=new CodexConnection(home,origin);
            string main=Path.Combine(home,"config.toml"), catalog=Path.Combine(home,"sub2-team.models.json"), saved=Path.Combine(home,"sub2-team.config.toml");
            string toml=CodexDefaultProfile.Team("model_reasoning_effort = 'ultra'\n[mcp_servers.demo]\ncommand='echo'\n","gpt-6.2-sol",origin+"/v1",false,catalog);
            File.WriteAllText(main,toml);
            Check(Sync(conn,Data)=="gpt-6.2-sol" && conn.Effort=="ultra" && conn.Summary.Contains("内置能力表"),"Retain valid preference");
            var timeout=new Reply {Body=Data,OnSend=n=>{if(n==1)throw new TaskCanceledException();}};
            Check(Fetch(conn,timeout,CancellationToken.None)=="gpt-6.2-sol" && timeout.Attempts==2,"Retry one timed out catalog request");
            var broken=new Reply {Body=Data,OnSend=n=>{if(n==1)throw new HttpRequestException();}};
            Check(Fetch(conn,broken,CancellationToken.None)=="gpt-6.2-sol" && broken.Attempts==2,"Retry connection failure");
            string previousCatalog=File.ReadAllText(catalog);
            var stalled=new Reply {OnSend=n=>{throw new TaskCanceledException();}};
            try { Fetch(conn,stalled,CancellationToken.None); throw new Exception("Timeout expected"); } catch(OperationCanceledException) {}
            Check(stalled.Attempts==2 && File.ReadAllText(catalog)==previousCatalog,"Bound retries and preserve last catalog");
            using(var cancel=new CancellationTokenSource()) {
                var stop=new Reply {OnSend=n=>{cancel.Cancel();throw new TaskCanceledException();}};
                try { Fetch(conn,stop,cancel.Token); throw new Exception("Cancellation expected"); } catch(OperationCanceledException) {}
                Check(stop.Attempts==1,"Never retry user cancellation");
            }
            var denied=new Reply {Body="{}",Status=System.Net.HttpStatusCode.Unauthorized};
            try { Fetch(conn,denied,CancellationToken.None); throw new Exception("401 expected"); } catch(CodexSetupException) {}
            Check(denied.Attempts==1 && File.ReadAllText(catalog)==previousCatalog,"Never retry or bypass a rejected key");
            var cockpit=SwitchSession.CreateTeam(origin,delegate {},true);
            cockpit.StartStep("catalog"); cockpit.CompleteFailed(new TaskCanceledException(),"连接 CPA 服务超时");
            Check(!cockpit.TroubleshootHints.Any(x=>x.Contains("Switchbox")) && cockpit.TroubleshootHints.Any(x=>x.Contains("CPA")),"CPA troubleshooting must not mention Switchbox");
            string old=serializer.Serialize(new {models=new[]{new {slug=Astra,display_name=Astra,description="CPA 代理模型",visibility="list",supported_in_api=true,
                supported_reasoning_levels=new[]{"low","medium","high"}.Select(x=>new {effort=x}).ToArray()}}});
            File.WriteAllText(saved,File.ReadAllText(saved).Replace("# CPA catalog v2","# legacy"));
            File.WriteAllText(catalog,old);
            Check(new CodexConnection(home,"https://another.example.invalid").MigrateLegacyCatalog()==false && File.ReadAllText(catalog)==old,"Never migrate another endpoint");
            Check(conn.MigrateLegacyCatalog() && !conn.MigrateLegacyCatalog(),"Legacy migration is idempotent");
            Check(File.ReadAllText(catalog).Contains("persistent") && File.ReadAllText(main).Contains("mcp_servers.demo") &&
                File.ReadAllText(main).Contains("shell_environment_policy") && CodexDefaultProfile.RootSetting(File.ReadAllText(main),"model")==Astra,"Repair removed selection without losing settings");
            File.WriteAllText(main,CodexDefaultProfile.WithSelection(toml,Astra,"persistent"));
            conn.RememberSelection();
            File.WriteAllText(main,CodexDefaultProfile.Official(toml));
            Check(!conn.IsActiveCatalog() && Sync(conn,Data)==Astra && conn.Effort=="persistent","Round-trip to official preserves saved CPA choice");
            File.WriteAllText(main,toml);
            File.WriteAllText(cache,"{\"models\":[{\"slug\":\"gpt-6.2-sol\",\"context_window\":400000,\"supports_parallel_tool_calls\":false,\"supported_reasoning_levels\":[{\"effort\":\"high\"},{\"effort\":\"ultra\"}]}]}");
            Sync(conn,Data);
            Check(conn.CatalogSource=="官方缓存" && File.ReadAllText(catalog).Contains("400000") && File.ReadAllText(catalog).Contains("\"supports_parallel_tool_calls\":false"),"Refresh tools and context from cache");
            string before=File.ReadAllText(catalog), beforeProfile=File.ReadAllText(saved);
            File.WriteAllText(cache,"{");
            foreach(string bad in new[]{Data,"{\"models\":[]}","{\"data\":[{\"id\":\"gpt-6.3-astra\",\"supported_reasoning_levels\":[]}]}","{\"data\":[{\"id\":\"gpt-6.3-astra\",\"visibility\":\"hide\"}]}"}) {
                bool rejected=false;
                try { Sync(conn,bad); } catch(CodexSetupException) {rejected=true;}
                Check(rejected && before==File.ReadAllText(catalog) && beforeProfile==File.ReadAllText(saved),"Bad update replaced catalog");
            }
            File.WriteAllText(cache,"{\"models\":[{\"slug\":\"gpt-6.2-sol\",\"supported_reasoning_levels\":[{\"effort\":\"high\"},{\"effort\":\"ultra\"}]}]}");
            foreach(string shape in new[]{"data","models"}) {
                string input="{\""+shape+"\":[{\""+(shape=="data"?"id":"slug")+"\":\"gpt-6.2-sol\",\"context_length\":90000,\"supported_reasoning_levels\":[{\"effort\":\"high\"}]}]}";
                Sync(conn,input);
                Check(conn.CatalogSource=="服务端" && conn.Effort=="high" && !File.ReadAllText(catalog).Contains("ultra") && File.ReadAllText(catalog).Contains("90000"),"Explicit service limits must win");
            }
            File.Delete(cache);
            bool failed=false;
            try {conn.CommitActive(()=>{throw new IOException("fixture");});} catch(IOException){failed=true;}
            Check(failed && File.ReadAllText(main)==toml,"Failed background commit must roll back config");
            failed=false;
            try {CodexDefaultProfile.ApplyProxyConfigAndAuth(home,"sk-synthetic",c=>"new",null,()=>{throw new IOException("fixture");});} catch(IOException){failed=true;}
            Check(failed && File.ReadAllText(main)==toml && !File.Exists(Path.Combine(home,"auth.json")),"Failed interactive commit must roll back profile");
            string previous=Path.Combine(home,"CPAplusQuota-0.1.10-beta.exe"), stable=Path.Combine(home,"CPAplusQuota.exe");
            Check(AppSelfUpdater.StableName(previous)==stable && AppSelfUpdater.StableName(stable)==null,"Canonical upgrade filename");
            File.WriteAllText(stable,"do not overwrite");
            Check(AppSelfUpdater.StableName(previous)==null,"Do not overwrite another copy");
            Console.WriteLine("PASS CPA catalog");
        } catch(Exception e) { Console.Error.WriteLine(e.Message+Environment.NewLine+e.StackTrace);Environment.ExitCode=1; } finally { Directory.Delete(home,true); }
    }
}
