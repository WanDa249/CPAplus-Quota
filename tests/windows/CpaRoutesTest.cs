using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;

internal sealed class CpaRoutesTest : HttpMessageHandler
{
    const string MainUrl="https://cpa.fixture.invalid", Alt="https://cpa-alt.fixture.invalid";
    const string Token="synthetic-routing-key";
    internal int Calls, Reads, Writes;
    internal string Last, Mode;
    internal CancellationTokenSource Cancel;
    static void Check(bool ok,string message) {if(!ok)throw new Exception(message);}
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)
    {
        Calls++;
        Last=req.RequestUri.GetLeftPart(UriPartial.Authority);
        Check(Last==MainUrl || Last==Alt,"unexpected origin");
        bool first=Last==MainUrl;
        bool health=req.RequestUri.AbsolutePath=="/healthz";
        int code=200;
        if(health) {
            Check(req.Method==HttpMethod.Get && req.Headers.Authorization==null && !req.Headers.Contains("Cookie") &&
                !req.Headers.Contains("X-CPA-Model-Capabilities") && req.RequestUri.Query=="","anonymous probes only");
            if(Mode=="cancel"){Cancel.Cancel();throw new TaskCanceledException();}
            if(Mode=="cert")throw new HttpRequestException("test",new AuthenticationException());
            if(Mode=="both" || (first && Mode=="down"))throw new HttpRequestException("test EOF");
            if(first && Mode=="timeout")throw new TaskCanceledException();
            if(first && Mode=="gateway")code=503;
        } else {
            Check(req.Headers.Authorization.Parameter==Token,"missing auth");
            if(req.Method!=HttpMethod.Get){Writes++;throw new HttpRequestException("lost reply");}
            Reads++;
            if(req.RequestUri.AbsolutePath=="/v1/models")
                Check(req.RequestUri.Query.Contains("client_version") && req.Headers.Contains("X-CPA-Model-Capabilities"),"model params");
            if(Mode=="auth")code=401;
            if(Mode=="limit")code=429;
            if(Mode=="redirect")code=302;
            if(Mode=="read" && first)throw new HttpRequestException("EOF on read");
        }
        string body=health?"{\"status\":\"ok\"}":req.RequestUri.AbsolutePath=="/v1/models"?
            "{\"data\":[{\"id\":\"gpt-6.3-astra\"}]}":"{\"accounts\":[]}";
        var reply=new HttpResponseMessage((HttpStatusCode)code){Content=new StringContent(body)};
        if(Mode!="imposter")reply.Headers.Add("X-CPA-Maintenance-Gate","active");
        return Task.FromResult(reply);
    }

    static void Main()
    {
        Check(CpaRoutes.Alternate(MainUrl)==Alt && CpaRoutes.Alternate(MainUrl+".invalid")==null &&
            CpaRoutes.Alternate("https://custom.invalid")==null && CpaRoutes.Alternate(Alt)==null,"exact pins");
        string home=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(home);
        var conn=new CodexConnection(home,MainUrl);
        foreach(string mode in new[]{"ok","down","gateway","timeout","read","both","cert","auth","limit","redirect","imposter","cancel"}) {
            CpaRoutes.Remember(false,false);
            var h=new CpaRoutesTest{Mode=mode,Cancel=new CancellationTokenSource()};
            string file=Path.Combine(home,"config.toml");
            string before=File.Exists(file)?File.ReadAllText(file):null;
            bool failed=false;
            try {
                conn.RefreshAsync(Token,"0.180.0",h,h.Cancel.Token).GetAwaiter().GetResult();
            } catch(Exception e) {
                if(!(e is HttpRequestException || e is OperationCanceledException || e is CodexSetupException || e is QuotaAuthException))throw;
                failed=true;
            }
            bool alt=mode=="down"||mode=="timeout"||mode=="read"||mode=="gateway";
            Check(failed==(mode!="ok"&&!alt),"unexpected outcome "+mode);
            if(!failed) {
                Check(conn.LaunchOrigin==(alt?Alt:MainUrl),"launch route");
                Check(CpaRoutes.PreferAlternate(false)==alt && !CpaRoutes.PreferAlternate(true),"route memory scope");
                string path=Path.Combine(home,"config.toml");
                string config=CodexDefaultProfile.Team("","gpt-6.3-astra",conn.LaunchOrigin+"/v1",false,Path.Combine(home,"sub2-team.models.json"));
                File.WriteAllText(path,config);
                Check(conn.IsActiveCatalog(),"saved selection not recognized");
            } else {
                Check(h.Calls==(mode=="both"||mode=="auth"||mode=="limit"||mode=="redirect"?2:1),"unexpected retry "+mode);
                Check(!CpaRoutes.PreferAlternate(false),"failed route remembered");
                Check(File.ReadAllText(file)==before,"failed route changed profile");
            }
            Console.WriteLine("PASS route "+mode);
        }
        var q=new CpaRoutesTest {Mode="read"};
        using(var api=new QuotaApi(q,MainUrl)) {
            api.ReadAsync(Token,CancellationToken.None).GetAwaiter().GetResult();
            Check(q.Reads==2 && q.Last==Alt && CpaRoutes.PreferAlternate(false),"quota failover");
        }
        var next=new CpaRoutesTest();
        using(var api=new QuotaApi(next,MainUrl)) {
            api.ReadAsync(Token,CancellationToken.None).GetAwaiter().GetResult();
            Check(next.Last==Alt && next.Reads==1 && next.Calls==2,"sticky validated route");
            try {api.RefreshAsync(Token,"sample",CancellationToken.None).GetAwaiter().GetResult();}catch(HttpRequestException){}
            try {api.SelectAccountAsync(Token,"sample",CancellationToken.None).GetAwaiter().GetResult();}catch(HttpRequestException){}
            // Non-idempotent writes route once to the remembered healthy origin (Alt) without replaying.
            Check(next.Writes==2 && next.Calls==4 && next.Last==Alt,"no write replay");
        }
        Console.WriteLine("PASS scoped memory, quota failover, no write replay");
    }
}
