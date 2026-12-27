using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

internal sealed class CpaNetworkTest : HttpMessageHandler
{
    int calls;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.Method != HttpMethod.Get || request.RequestUri.AbsoluteUri != "https://offline.invalid/healthz" || request.Headers.Authorization != null || request.Headers.Contains("Cookie") || request.Headers.ConnectionClose != true)
            throw new Exception("Health probe changed scope");
        calls++;
        if (calls == 2) throw new HttpRequestException("secret-text",new WebException("secret-peer",WebExceptionStatus.SecureChannelFailure));
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }
    public static void Main()
    {
        if (!CpaNetwork.IsTunnel("Meta Tunnel") || !CpaNetwork.IsTunnel("wireguard tunnel") || CpaNetwork.IsTunnel("Ethernet") || CpaNetwork.IsTunnel("Hyper-V Virtual Ethernet Adapter")) throw new Exception("Tunnel detection");
        var fake=new CpaNetworkTest();
        string result=CpaNetwork.CheckAsync("https://offline.invalid",fake).GetAwaiter().GetResult();
        if (fake.calls!=3 || !result.Contains("2/3") || !result.Contains("TLS") || result.Contains("secret")) throw new Exception("Probe reporting");
        Console.WriteLine("PASS: tunnel hints, scoped anonymous health requests, TLS error isolation, no raw errors");
    }
}
