using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

internal static class CpaRoutes
{
    // Only the release operator's exact HTTPS origin may use its paired host.
    internal static string Alternate(string origin)
    {
        if(!Brand.CpaOnly || String.IsNullOrEmpty(origin))return null;
#if QUOTA_FIXTURE
        if(origin=="https://cpa.fixture.invalid")return "https://cpa-alt.fixture.invalid";
#endif
        using(var sha=SHA256.Create()) {
            string digest=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(origin))).Replace("-","");
            if(digest!="5F8C093B940DBC1AD8E9B6F0548F13A93ABBC62B106E95F9C2F78862BC372C7F")return null;
        }
        return origin.Replace("https://cpa.","https://cpa-alt.");
    }

    internal static bool Owns(string origin,string baseUrl)
    {
        if(baseUrl==origin+"/v1")return true;
        string alt=Alternate(origin);
        return alt!=null && baseUrl==alt+"/v1";
    }

    private static string Slot(bool system) {return system?"CpaAltUntilSystem":"CpaAltUntilDirect";}

    internal static bool PreferAlternate(bool system)
    {
        try {
            using(var key=Registry.CurrentUser.OpenSubKey(Brand.SettingsPath)) {
                object value=key==null?null:key.GetValue(Slot(system));
                long now=DateTime.UtcNow.Ticks;
                return value is long && (long)value>now && (long)value-now<=TimeSpan.FromMinutes(15).Ticks;
            }
        } catch(IOException) {} catch(UnauthorizedAccessException) {} catch(System.Security.SecurityException) {}
        return false;
    }

    internal static void Remember(bool system,bool alternate)
    {
        if(PreferAlternate(system)==alternate)return;
        try {
            using(var key=Registry.CurrentUser.CreateSubKey(Brand.SettingsPath)) {
                if(alternate)key.SetValue(Slot(system),DateTime.UtcNow.AddMinutes(15).Ticks,RegistryValueKind.QWord);
                else key.DeleteValue(Slot(system),false);
            }
        } catch(IOException) {} catch(UnauthorizedAccessException) {} catch(System.Security.SecurityException) {}
    }

    internal static bool Transient(int status)
    {
        return status==502 || status==503 || status==504 || (status>=520 && status<=524);
    }

    // The caller must supply a no-redirect client with no default credentials.
    internal static Task<bool> Probe(HttpClient client,string origin,CancellationToken cancel,Action<string> progress,string label)
    {
        return Probe(client,origin,cancel,progress,label,null,false);
    }

    internal static async Task<bool> Probe(HttpClient client,string origin,CancellationToken cancel,Action<string> progress,string label,HttpClient native,bool preferNative)
    {
        bool useNative=native!=null && preferNative;
        for(int attempt=0;attempt<2;attempt++) {
            cancel.ThrowIfCancellationRequested();
            HttpClient channel=useNative?native:client;
            string channelName=useNative?"WinHTTP":".NET";
            var clock=Stopwatch.StartNew();
            bool transientFailure=false;
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel))
            using(var request=new HttpRequestMessage(HttpMethod.Get,origin+"/healthz")) {
                timeout.CancelAfter(TimeSpan.FromSeconds(6));
                request.Headers.CacheControl=new System.Net.Http.Headers.CacheControlHeaderValue {NoCache=true,NoStore=true};
                HttpResponseMessage reply=null;
                try {
                    reply=await channel.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
                } catch(OperationCanceledException) {
                    cancel.ThrowIfCancellationRequested();
                    transientFailure=true;
                } catch(HttpRequestException e) {
                    cancel.ThrowIfCancellationRequested();
                    bool blocked;
                    CpaTransport.Failure(e,out blocked);
                    if(blocked)throw;
                    transientFailure=true;
                }
                if(reply!=null)using(reply) {
                    cancel.ThrowIfCancellationRequested();
                    if(progress!=null)progress(label+" · "+channelName+" · HTTP "+(int)reply.StatusCode+" · "+clock.ElapsedMilliseconds+" ms");
                    if(Transient((int)reply.StatusCode) || (int)reply.StatusCode==404)return false;
                    System.Collections.Generic.IEnumerable<string> gate;
                    if((int)reply.StatusCode!=200 || !reply.Headers.TryGetValues("X-CPA-Maintenance-Gate",out gate) ||
                        !gate.SequenceEqual(new[]{"active"}))
                        throw new HttpRequestException(label+"健康检查异常，已停止自动选路。");
                    return true;
                }
            }
            if(progress!=null)progress(label+" · "+channelName+" 连接失败 · "+clock.ElapsedMilliseconds+" ms");
            if(transientFailure && native!=null && attempt==0) {
                useNative=!useNative;
                continue;
            }
            return false;
        }
        return false;
    }
}
