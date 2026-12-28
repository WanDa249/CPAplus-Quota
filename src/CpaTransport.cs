using System;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;

// Only the two idempotent CPA reads may change channels. Never replay writes.
internal sealed class CpaTransport : IDisposable
{
    private readonly HttpClient primary, native;
    private readonly bool systemProxy, distinctNative;
    private static readonly object gate=new object();
    private static string preferredOrigin;
    private static DateTime preferNativeUntil;
    internal string ReadOrigin {get;private set;}
    internal string LastRead {get;private set;}

    internal CpaTransport(HttpMessageHandler handler=null,HttpMessageHandler alternate=null)
    {
        if(handler==null) {
            var standard=ServiceEndpoint.CreateHttpHandler();
            systemProxy=standard.UseProxy;
            handler=standard;
            alternate=new WinHttpReadHandler(systemProxy);
        }
        primary=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(125),MaxResponseContentBufferSize=8*1024*1024};
        if(alternate!=null) {
            distinctNative=alternate!=handler;
            native=new HttpClient(alternate,distinctNative){Timeout=TimeSpan.FromSeconds(15),MaxResponseContentBufferSize=8*1024*1024};
        }
    }

    internal async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel,Action<string> progress=null)
    {
        LastRead=null;
        ReadOrigin=null;
        var uri=request.RequestUri;
        bool models=uri.AbsolutePath=="/v1/models";
        string origin=uri.GetLeftPart(UriPartial.Authority);
        string alternate=CpaRoutes.Alternate(origin);
        if(request.Method!=HttpMethod.Get || (!models && uri.AbsolutePath!="/v1/me/quotas")) {
            // Route non-idempotent CPA writes to the currently remembered healthy origin once.
            // Never replay writes on failure.
            if(alternate!=null && CpaRoutes.PreferAlternate(systemProxy)) {
                string selected=alternate;
                ReadOrigin=selected;
                using(var forwarded=new HttpRequestMessage(request.Method,new Uri(selected+uri.PathAndQuery))) {
                    foreach(var header in request.Headers)forwarded.Headers.Add(header.Key,header.Value);
                    if(request.Content!=null)forwarded.Content=request.Content;
                    return await primary.SendAsync(forwarded,cancel);
                }
            }
            return await primary.SendAsync(request,cancel);
        }
        if(alternate==null)return await ReadAsync(request,uri,true,cancel,progress);
        bool backup=CpaRoutes.PreferAlternate(systemProxy);
        for(int i=0;i<2;i++,backup=!backup) {
            string selected=backup?alternate:origin;
            string label=backup?"备用线路":"主线路";
            string probeScope=selected+(systemProxy?"/system":"/direct");
            bool preferNative;
            lock(gate)preferNative=native!=null && preferredOrigin==probeScope && DateTime.UtcNow<preferNativeUntil;
            if((models || backup || i>0) && !await CpaRoutes.Probe(primary,selected,cancel,progress,label,distinctNative?native:null,preferNative))continue;
            cancel.ThrowIfCancellationRequested();
            HttpResponseMessage reply;
            try {
                // Reuse only the read path and query. Never accept a redirect target.
                reply=await ReadAsync(request,new Uri(selected+uri.PathAndQuery),true,cancel,
                    progress==null?null:(Action<string>)(s=>progress(label+" · "+s)));
            } catch(Exception e) {
                cancel.ThrowIfCancellationRequested();
                if(i!=0 || !(e is OperationCanceledException || e is HttpRequestException))throw;
                bool blocked;
                Failure(e,out blocked);
                if(blocked)throw;
                continue;
            }
            if(i==0 && CpaRoutes.Transient((int)reply.StatusCode)) {reply.Dispose();continue;}
            LastRead=label+" · "+LastRead;
            if(reply.IsSuccessStatusCode) {
                ReadOrigin=selected;
                CpaRoutes.Remember(systemProxy,backup);
            }
            return reply;
        }
        LastRead="主备线路均无法连接，保留当前配置";
        throw new HttpRequestException(LastRead);
    }

    private async Task<HttpResponseMessage> ReadAsync(HttpRequestMessage request,Uri uri,bool allowRetry,CancellationToken cancel,Action<string> progress)
    {
        bool models=uri.AbsolutePath=="/v1/models";
        string scope=uri.GetLeftPart(UriPartial.Authority)+(systemProxy?"/system":"/direct");
        bool useNative;
        lock(gate)useNative=native!=null && preferredOrigin==scope && DateTime.UtcNow<preferNativeUntil;
        string history="";
        for(int attempt=0;;attempt++) {
            cancel.ThrowIfCancellationRequested();
            string name=useNative?"WinHTTP":".NET";
            var clock=Stopwatch.StartNew();
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel))
            using(var get=new HttpRequestMessage(HttpMethod.Get,uri)) {
                foreach(var header in request.Headers)get.Headers.Add(header.Key,header.Value);
                deadline.CancelAfter(TimeSpan.FromSeconds(models?15:8));
                HttpResponseMessage response;
                try {
                    response=await (useNative?native:primary).SendAsync(get,deadline.Token);
                } catch(Exception error) {
                    cancel.ThrowIfCancellationRequested();
                    if(!(error is OperationCanceledException || error is HttpRequestException))throw;
                    bool blocked;
                    string reason=Failure(error,out blocked);
                    LastRead=history+name+" "+clock.ElapsedMilliseconds+" ms · "+reason;
                    bool retry=allowRetry && !blocked && attempt==0 && native!=null;
                    if(progress!=null)progress(LastRead+(retry?"，改用 "+(useNative?".NET":"WinHTTP")+"（2/2）":""));
                    if(!retry)throw;
                    history=LastRead+" → ";
                    useNative=!useNative;
                    continue;
                }
                if(cancel.IsCancellationRequested) { response.Dispose(); cancel.ThrowIfCancellationRequested(); }
                LastRead=history+name+" "+clock.ElapsedMilliseconds+" ms · HTTP "+(int)response.StatusCode;
                if(progress!=null)progress(LastRead);
                if(native!=null && response.IsSuccessStatusCode)lock(gate) {
                    if(useNative) {preferredOrigin=scope;preferNativeUntil=DateTime.UtcNow.AddMinutes(10);}
                    else if(preferredOrigin==scope)preferredOrigin=null;
                }
                return response;
            }
        }
    }

    internal static string Failure(Exception error,out bool blocked)
    {
        blocked=false;
        if(error is OperationCanceledException)return "请求超时";
        string reason="网络连接失败";
        for(Exception e=error;e!=null;e=e.InnerException) {
            var web=e as WebException;
            if(e is AuthenticationException || (web!=null && web.Status==WebExceptionStatus.TrustFailure)) {
                blocked=true;return "TLS 证书校验失败";
            }
            if(e is COMException) {
                int code=e.HResult & 65535;
                blocked=code==12175 || code==12037 || code==12038 || code==12045 || code==12057 || code==12170 || code==12179;
                return (blocked?"证书校验失败 ":"WinHTTP 错误 ")+code;
            }
            if(web!=null)reason=web.Status.ToString();
        }
        return reason;
    }

    public void Dispose() { primary.Dispose(); if(native!=null)native.Dispose(); }
}

// Keep Bearer headers inside the process. WinHTTP uses a fresh request, not a child process.
internal sealed class WinHttpReadHandler : HttpMessageHandler
{
    private readonly bool systemProxy;
    internal WinHttpReadHandler(bool systemProxy) { this.systemProxy=systemProxy; }

    internal static bool IsAllowedReadPath(string path)
    {
        if (String.IsNullOrEmpty(path)) return false;
        if (path == "/healthz" || path == "/v1/models" || path == "/v1/me/quotas" ||
            path == "/api/v1/settings/public" || path == "/api/v1/team-budget" ||
            path == "/api/v1/team-budget/balance" || path == "/api/v1/keys" ||
            path == "/api/v1/keys/codex-devices" || path == "/api/v1/groups/available")
            return true;
        if (path.StartsWith("/api/v1/keys/", StringComparison.Ordinal)) {
            string rest = path.Substring("/api/v1/keys/".Length);
            int id;
            return rest.Length > 0 && rest.IndexOf('/') < 0 && Int32.TryParse(rest, out id) && id > 0;
        }
        return false;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message,CancellationToken token)
    {
        var uri=message.RequestUri;
        if(message.Method!=HttpMethod.Get || uri.Scheme!=Uri.UriSchemeHttps || uri.UserInfo.Length!=0 ||
           !IsAllowedReadPath(uri.AbsolutePath))
            throw new InvalidOperationException("Expected an allowed HTTPS read.");
        return Task.Run(()=>Read(message,token),token);
    }

    private HttpResponseMessage Read(HttpRequestMessage message,CancellationToken token)
    {
        dynamic http=null;
        try {
            var uri=message.RequestUri;
            var proxy=systemProxy?WebRequest.DefaultWebProxy:null;
            var route=proxy==null?null:proxy.GetProxy(uri);
            token.ThrowIfCancellationRequested();
            http=Activator.CreateInstance(Type.GetTypeFromProgID("WinHttp.WinHttpRequest.5.1",true));
            http.Open("GET",uri.AbsoluteUri,true);
            http.Option[6]=false; // EnableRedirects
            http.Option[4]=0;     // SslErrorIgnoreFlags
            http.Option[18]=true; // EnableCertificateRevocationCheck
            http.SetAutoLogonPolicy(2); // Never send Windows logon credentials.
            if(route==null || route==uri)http.SetProxy(1);
            else if(route.Scheme==Uri.UriSchemeHttp && route.UserInfo.Length==0)http.SetProxy(2,route.Authority);
            else throw new HttpRequestException("Unsupported proxy configuration.");
            http.SetTimeouts(5000,5000,5000,15000);
            foreach(var header in message.Headers)http.SetRequestHeader(header.Key,String.Join(", ",header.Value));
            token.ThrowIfCancellationRequested();
            http.Send();
            while(!http.WaitForResponse(1)) {
                if(token.IsCancellationRequested) {http.Abort();token.ThrowIfCancellationRequested();}
            }
            token.ThrowIfCancellationRequested();
            var status=(HttpStatusCode)(int)http.Status;
            var bytes=(byte[])http.ResponseBody;
            var response=new HttpResponseMessage(status){Content=new ByteArrayContent(bytes??new byte[0])};
            try {
                string gateHeader=(string)http.GetResponseHeader("X-CPA-Maintenance-Gate");
                if(!String.IsNullOrEmpty(gateHeader))response.Headers.TryAddWithoutValidation("X-CPA-Maintenance-Gate",gateHeader);
            } catch(COMException) { }
            return response;
        } catch(COMException error) {
            if((error.ErrorCode & 65535)==12002)throw new TaskCanceledException("WinHTTP timeout");
            throw new HttpRequestException("WinHTTP request failed",error);
        } catch(Exception error) {
            if(error is OperationCanceledException || error is HttpRequestException)throw;
            throw new HttpRequestException("WinHTTP unavailable",error);
        } finally {
            if((object)http!=null)Marshal.FinalReleaseComObject((object)http);
        }
    }
}
