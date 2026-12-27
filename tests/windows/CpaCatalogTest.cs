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
    private sealed class UpdateReply : HttpMessageHandler
    {
        internal int Calls;
        internal Exception Error;
        internal int Code=200;
        internal string Checksum;
        internal bool Truncate;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)
        {
            Calls++;
            if(Calls==1 && Error!=null)throw Error;
            string body=req.RequestUri.AbsolutePath.EndsWith(".txt")?Checksum:"abc";
            var content=new StringContent(body);
            if(Truncate && body=="abc") {content.Headers.ContentLength=100;Truncate=false;}
            return Task.FromResult(new HttpResponseMessage((System.Net.HttpStatusCode)Code){Content=content});
        }
    }
    private static void DeleteTestChild(string path)
    {
        Check(SpinWait.SpinUntil(delegate {
            try {File.Delete(path);return true;} catch(UnauthorizedAccessException){return false;} catch(IOException){return false;}
        },5000),"Test child file still locked: "+Path.GetFileName(path));
    }
    private static void TestUpdate(string home)
    {
        var release=new CpaPublicRelease {AssetName="app.exe",DownloadUrl="https://github.com/example/app.exe"};
        var staged=Path.Combine(home,"update.tmp");
        foreach(Exception error in new Exception[]{new HttpRequestException("TLS write",new System.Net.WebException("reset")),new TaskCanceledException()}) {
            var handler=new UpdateReply {Error=error};
            CpaPublicUpdater.DownloadReleaseAsync(release,staged,null,CancellationToken.None,handler).GetAwaiter().GetResult();
            Check(handler.Calls==2 && File.ReadAllText(staged)=="abc","Retry interrupted public download once");
            File.Delete(staged);
        }
        foreach(var handler in new[]{new UpdateReply{Code=403},new UpdateReply{Error=new HttpRequestException("TLS",new System.Security.Authentication.AuthenticationException())}}) {
            try {CpaPublicUpdater.DownloadReleaseAsync(release,staged,null,CancellationToken.None,handler).GetAwaiter().GetResult();throw new Exception("Expected download rejection");}
            catch(HttpRequestException) {}
            Check(handler.Calls==1 && !File.Exists(staged),"Do not retry certificate or HTTP rejection");
        }
        release.ChecksumsUrl="https://github.com/example/SHA256SUMS.txt";
        foreach(string sums in new[]{"missing",new string('0',64)+"  app.exe"}) {
            var handler=new UpdateReply {Checksum=sums};
            try {CpaPublicUpdater.DownloadReleaseAsync(release,staged,null,CancellationToken.None,handler).GetAwaiter().GetResult();throw new Exception("Accepted invalid hash");}
            catch(InvalidDataException) {}
            Check(handler.Calls==(sums=="missing"?1:2),"Never retry integrity errors");
            File.Delete(staged);
        }
        var truncated=new UpdateReply {Truncate=true,Checksum="ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad  app.exe"};
        int retries=0;
        CpaPublicUpdater.DownloadReleaseAsync(release,staged,null,CancellationToken.None,truncated,()=>retries++).GetAwaiter().GetResult();
        Check(truncated.Calls==4 && retries==1 && File.ReadAllText(staged)=="abc","Re-download truncated file and validate checksum");
        File.Delete(staged);
        var cancelled=new UpdateReply();
        try {CpaPublicUpdater.DownloadReleaseAsync(release,staged,null,new CancellationToken(true),cancelled).GetAwaiter().GetResult();throw new Exception("Cancelled request started");}
        catch(OperationCanceledException) {}
        Check(cancelled.Calls==0,"Never retry cancellation");
        var old=Path.Combine(home,"app.exe");
        File.WriteAllText(old,"installed");
        foreach(string mode in new[]{"invalid","early-exit","hung","crash-after-signal","ready"}) {
            if(mode=="invalid")File.WriteAllText(staged,"not executable");
            else File.Copy(typeof(CpaCatalogTest).Assembly.Location,staged);
            Environment.SetEnvironmentVariable("QUOTA_TEST_HANDOFF",mode);
            bool failed=false;
            try {AppSelfUpdater.InstallAndConfirm(old,staged,mode=="hung"?800:10000);}
            catch(IOException) {failed=true;}
            if(mode!="ready") {
                Check(failed && File.ReadAllText(old)=="installed" && Directory.GetFiles(home,"app.exe.old*").Length==0,"Restore after "+mode);
                DeleteTestChild(staged);
            } else Check(!failed && new FileInfo(old).Length>1000,"Confirmed new child");
        }
        DeleteTestChild(old);
        Environment.SetEnvironmentVariable("QUOTA_TEST_HANDOFF",null);
        Console.WriteLine("PASS updater retries, rejections, failed launch, early exit, timeout rollback and ready signal");
    }
    private static void TestSpeed(string dir)
    {
        const string origin="https://speed.example.invalid";
        var conn=new CodexConnection(dir,origin);
        string path=Path.Combine(dir,"config.toml"),catalog=Path.Combine(dir,"sub2-team.models.json");
        string official="service_tier = 'priority' # keep\n[features]\nfast_mode = true\n[desktop]\nreduced-motion-preference = 'on'\n[profiles.other]\nservice_tier = 'flex'\n";
        string standard=CodexDefaultProfile.Team(official,Astra,origin+"/v1",false,catalog);
        Check(CodexDefaultProfile.RootSetting(standard,"service_tier")=="default","never inherit official priority");
        File.WriteAllText(path,standard);
        string fast="{\"data\":[{\"id\":\"gpt-6.3-astra\",\"service_tiers\":[{\"id\":\"priority\",\"name\":\"Fast\",\"description\":\"higher usage\"}]}]}";
        Sync(conn,fast);
        Check(!conn.Fast && conn.ReadSpeed().Supported,"default off, explicit priority supported");
        var view=conn.ReadSpeed();
        File.AppendAllText(path,"# external edit\n");
        bool rejected=false;
        try {conn.SetSpeed(view,true);} catch(CodexSetupException){rejected=true;}
        Check(rejected && File.ReadAllText(path).EndsWith("# external edit\n"),"stale view must not overwrite config");
        conn.SetSpeed(conn.ReadSpeed(),true);
        string active=File.ReadAllText(path);
        Check(CodexDefaultProfile.RootSetting(active,"service_tier")=="priority" && active.Contains("service_tier = 'flex'"),"only change root speed");
        Check(new CodexConnection(dir,origin).ReadSpeed().Enabled,"remember after restart");
        conn.RememberSelection();
        string restored=CodexDefaultProfile.Official(active);
        Check(restored.Contains("service_tier = 'priority' # keep") && !restored.Contains("# CPA original") && restored.Contains("service_tier = 'flex'"),"restore official and preserve nested profile");
        File.WriteAllText(path,restored);
        Check(!conn.ReadSpeed().Supported && !new CodexConnection(dir,"https://else.example.invalid").ReadSpeed().Supported,"no edits outside managed CPA");
        Sync(conn,fast);
        Check(conn.Fast,"restore managed preference after official");
        File.WriteAllText(path,CodexDefaultProfile.Team(restored,Astra,origin+"/v1",false,catalog,fast:conn.Fast));
        conn.SetSpeed(conn.ReadSpeed(),false);
        Check(!conn.ReadSpeed().Enabled && CodexDefaultProfile.RootSetting(File.ReadAllText(path),"service_tier")=="default","disable speed");
        conn.SetSpeed(conn.ReadSpeed(),true);
        Sync(conn,Data);
        conn.CommitActive(delegate {});
        Check(!conn.Fast && !conn.ReadSpeed().Supported && !conn.ReadSpeed().Enabled,"remove unsupported tier");
        rejected=false;
        try {conn.SetSpeed(conn.ReadSpeed(),true);} catch(CodexSetupException){rejected=true;}
        Check(rejected && !conn.ReadSpeed().Enabled,"unknown capability denied");
        Check(CodexDefaultProfile.RootSetting(CodexDefaultProfile.Official(CodexDefaultProfile.Team("",Astra,origin+"/v1",false,catalog,fast:true)),"service_tier")==null,"restore absent tier");
        string cache=Path.Combine(dir,"models_cache.json");
        File.WriteAllText(cache,"{\"models\":[{\"slug\":\"gpt-6.3-astra\",\"service_tiers\":[{\"id\":\"priority\",\"name\":\"Fast\",\"description\":\"higher usage\"}]}]}");
        Sync(conn,Data);
        Check(conn.ReadSpeed().Supported && !conn.Fast,"official tier without server override, not automatically re-enabled");
        File.WriteAllText(path,standard.Replace("fast_mode = true","fast_mode = false"));
        Check(!conn.ReadSpeed().Supported,"respect explicit feature opt-out");
        File.WriteAllText(path,standard);
        Sync(conn,"{\"models\":[{\"slug\":\"gpt-6.3-astra\",\"service_tiers\":[]}]}");
        Check(!conn.ReadSpeed().Supported,"explicit empty tier list beats cache");
        File.WriteAllText(path,standard);
        Sync(conn,fast);
        string profilePath=Path.Combine(dir,"sub2-team.config.toml");
        File.SetAttributes(profilePath,FileAttributes.ReadOnly);
        bool failed=false;
        try {conn.SetSpeed(conn.ReadSpeed(),true);}
        catch(IOException){failed=true;}
        catch(UnauthorizedAccessException){failed=true;}
        finally {File.SetAttributes(profilePath,FileAttributes.Normal);}
        Check(failed && File.ReadAllText(path)==standard && !conn.ReadSpeed().Enabled,"roll back when managed profile write fails");
        Check(CodexConnection.MotionHint(standard,true).Contains("已开启") && CodexConnection.MotionHint("",false).Contains("Windows 动画已关闭"),"motion settings");
        Console.WriteLine("PASS speed: opt-in, stale writes, restart, fallback, isolation, motion");
    }
    public static void Main(string[] args)
    {
        if(args.Length>0 && args[0]=="--after-update") {
            string mode=Environment.GetEnvironmentVariable("QUOTA_TEST_HANDOFF");
            if(mode=="hung")Thread.Sleep(30000);
            if(mode=="ready" || mode=="crash-after-signal")using(var ready=AppSelfUpdater.OpenReadyEvent(args)){ready.Set();if(mode=="ready")Thread.Sleep(900);}
            return;
        }
        string home = Path.Combine(Path.GetTempPath(), "cpa-catalog-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(home);
        try {
            string networkHome=Directory.CreateDirectory(Path.Combine(home,"transport")).FullName;
            TestSpeed(Directory.CreateDirectory(Path.Combine(home,"speed")).FullName);
            TestChannels(networkHome);
            var weeklyTrial=new QuotaAccount{supported=true,weekly=new QuotaWindow{remainingPercent=35}};
            Check(AccountPresentation.TrialNote(weeklyTrial)=="" && AccountPresentation.QuotaParts(weeklyTrial,true)[0]=="周35%","legacy quota");
            weeklyTrial.trialGuard="critical";weeklyTrial.trialUsedPercent=24;weeklyTrial.trialLimitPercent=20;
            Check(AccountPresentation.TrialNote(weeklyTrial)=="个人已用 24% / 上限 20%" && AccountPresentation.QuotaParts(weeklyTrial,true)[0]=="共享周35%" && AccountPresentation.UnavailableHint(weeklyTrial).Contains("核账"),"weekly trial cap");
            weeklyTrial.trialGuard="protected";
            Check(AccountPresentation.UnavailableHint(weeklyTrial).Contains("余量不足"),"preventive guard");
            Console.WriteLine("PASS weekly guard, personal usage and shared remaining quota");
            TestUpdate(Directory.CreateDirectory(Path.Combine(home,"updates")).FullName);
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
