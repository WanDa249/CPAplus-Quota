using System;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Threading.Tasks;

internal static class CpaNetwork
{
    internal static bool IsTunnel(string name)
    {
        foreach (var token in new[] { "Meta Tunnel", "Wintun", "WireGuard", "Mihomo", "Clash", "sing-box", "tun2socks" })
            if ((name ?? "").IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    internal static string TunnelHint()
    {
        try {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
                if (adapter.OperationalStatus == OperationalStatus.Up &&
                    (adapter.NetworkInterfaceType == NetworkInterfaceType.Tunnel || IsTunnel(adapter.Description) || IsTunnel(adapter.Name)))
                    return "检测到活动隧道网卡。关闭系统代理也可能经过 TUN，实际路由需另行确认。";
            return "未识别到常见活动隧道网卡，不代表一定直连。";
        } catch (NetworkInformationException) { return "无法读取网卡状态。"; }
    }

    internal static async Task<string> CheckAsync(string origin, HttpMessageHandler handler)
    {
        using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) }) {
            string url = ServiceEndpoint.Normalize(origin) + "/healthz";
            int passed = 0;
            var results = new string[3];
            for (int i=0; i<results.Length; i++) {
                var clock = Stopwatch.StartNew();
                string status;
                using (var request = new HttpRequestMessage(HttpMethod.Get, url)) {
                    request.Headers.ConnectionClose = true;
                    try {
                        using (var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false)) {
                            status = ((int)response.StatusCode).ToString();
                            if (response.StatusCode == HttpStatusCode.OK) passed++;
                        }
                    } catch (OperationCanceledException) { status = "超时"; }
                    catch (HttpRequestException e) {
                        bool blocked;
                        status = CpaTransport.Failure(e, out blocked);
                        if (status == "SecureChannelFailure") status = "TLS 握手失败";
                        if (blocked) return "TLS 证书校验失败，已停止检测。";
                    }
                }
                results[i] = status + " (" + clock.ElapsedMilliseconds + " ms)";
            }
            return "健康检查 " + passed + "/3 成功：" + string.Join("、",results) + "。" +
                (passed==3 ? "仅验证入口，不代表模型长连接稳定。" : "请对照其他网络或检查代理线路。 ");
        }
    }
}
