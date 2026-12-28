using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class CodexMemberMismatchException : Exception {}
internal sealed class CodexDeviceAllowanceException : Exception {}
internal sealed class CodexDeviceUnavailableException : Exception {}

internal sealed class Sub2QuotaApi : IDisposable
{
    internal string Origin { get { return origin; } }
    private readonly Func<HttpMessageHandler> createHandler;
    private readonly Func<HttpMessageHandler> createFallbackReadHandler;
    private readonly object transportLock = new object();
    private HttpClient client;
    private bool transportDirty;
    private bool disposed;
    private readonly string origin;
    private readonly Func<string> loadRefresh;
    private readonly Action<string> saveRefresh;
    private readonly SemaphoreSlim session = new SemaphoreSlim(1, 1);
    private readonly Dictionary<long,string> pendingDevices = new Dictionary<long,string>();
    private string access;
    private DateTimeOffset refreshAt;

    private static string CredentialTarget(string origin)
    {
        return "Sub2/QuotaTray/" + ServiceEndpoint.Normalize(origin);
    }

    internal Sub2QuotaApi(string origin) : this(
        ServiceEndpoint.CreateHttpHandler,
        () => {
            var std = ServiceEndpoint.CreateHttpHandler();
            bool useProxy = std.UseProxy;
            std.Dispose();
            return new WinHttpReadHandler(useProxy);
        },
        origin,
        () => CredentialStore.Load(CredentialTarget(origin)),
        value => {
            string target = CredentialTarget(origin);
            if (value == null) CredentialStore.Remove(target);
            else CredentialStore.Save(target, value, "Sub2 member session");
        }) {}

    internal static Task<bool> DetectAsync(string origin, CancellationToken cancellation)
    {
        var std = ServiceEndpoint.CreateHttpHandler();
        bool useProxy = std.UseProxy;
        return DetectAsync(origin, std, new WinHttpReadHandler(useProxy), cancellation);
    }

    internal static Task<bool> DetectAsync(string origin, HttpMessageHandler handler, CancellationToken cancellation)
    {
        return DetectAsync(origin, handler, null, cancellation);
    }

    internal static async Task<bool> DetectAsync(string origin, HttpMessageHandler handler, HttpMessageHandler fallbackHandler, CancellationToken cancellation)
    {
        string url = ServiceEndpoint.Normalize(origin) + "/api/v1/settings/public";
        for (int attempt = 0; attempt < 2; attempt++)
        {
            HttpMessageHandler active = attempt == 0 ? handler : fallbackHandler;
            if (active == null) break;
            try
            {
                using (var probe = new HttpClient(active) { Timeout = TimeSpan.FromSeconds(6) })
                using (var response = await probe.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellation))
                {
                    if (response.StatusCode == HttpStatusCode.NotFound || response.StatusCode == HttpStatusCode.Unauthorized ||
                        response.StatusCode == HttpStatusCode.Forbidden || response.StatusCode == HttpStatusCode.MethodNotAllowed)
                        return false;
                    response.EnsureSuccessStatusCode();
                    if (response.Content.Headers.ContentType == null ||
                        !String.Equals(response.Content.Headers.ContentType.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
                        return false;
                    using (var body = await response.Content.ReadAsStreamAsync())
                    using (var buffer = new System.IO.MemoryStream()) {
                        const int limit = 128 * 1024;
                        var chunk = new byte[4096];
                        int size;
                        using (var read = CancellationTokenSource.CreateLinkedTokenSource(cancellation)) {
                            read.CancelAfter(TimeSpan.FromSeconds(6));
                            while ((size = await body.ReadAsync(chunk,0,chunk.Length,read.Token)) != 0) {
                                if (buffer.Length + size > limit) return false;
                                buffer.Write(chunk,0,size);
                            }
                        }
                        var serializer = new JavaScriptSerializer();
                        Envelope<PublicSettings> reply;
                        try { reply = serializer.Deserialize<Envelope<PublicSettings>>(Encoding.UTF8.GetString(buffer.ToArray())); }
                        catch (ArgumentException) { return false; }
                        catch (InvalidOperationException) { return false; }
                        return reply != null && reply.code == 0 && reply.data != null &&
                            reply.data.registration_enabled.HasValue && reply.data.totp_enabled.HasValue &&
                            !String.IsNullOrEmpty(reply.data.site_name);
                    }
                }
            }
            catch (Exception error)
            {
                cancellation.ThrowIfCancellationRequested();
                bool blocked;
                CpaTransport.Failure(error, out blocked);
                if (blocked || attempt > 0 || fallbackHandler == null || !(error is HttpRequestException || error is OperationCanceledException))
                    throw;
            }
        }
        return false;
    }

    public sealed class PublicSettings
    {
        public bool? registration_enabled { get; set; }
        public bool? totp_enabled { get; set; }
        public string site_name { get; set; }
    }

    internal Sub2QuotaApi(HttpMessageHandler handler, string serverOrigin,
                          Func<string> loadRefresh, Action<string> saveRefresh)
        : this(() => handler, null, serverOrigin, loadRefresh, saveRefresh) {}

    internal Sub2QuotaApi(Func<HttpMessageHandler> createHandler, string serverOrigin,
                          Func<string> loadRefresh, Action<string> saveRefresh)
        : this(createHandler, null, serverOrigin, loadRefresh, saveRefresh) {}

    internal Sub2QuotaApi(Func<HttpMessageHandler> createHandler, Func<HttpMessageHandler> createFallbackReadHandler,
                          string serverOrigin, Func<string> loadRefresh, Action<string> saveRefresh)
    {
        origin = ServiceEndpoint.Normalize(serverOrigin);
        this.loadRefresh = loadRefresh;
        this.saveRefresh = saveRefresh;
        this.createHandler = createHandler;
        this.createFallbackReadHandler = createFallbackReadHandler;
        client = CreateClient();
    }

    private HttpClient CreateClient()
    {
        return new HttpClient(createHandler()) { Timeout = TimeSpan.FromSeconds(10) };
    }

    internal void InvalidateTransport()
    {
        lock (transportLock) transportDirty = true;
    }

    // Every request on this instance holds the session gate. Replace the handler
    // only between requests, keeping credentials and pending device IDs intact.
    private HttpClient GetTransport()
    {
        lock (transportLock) {
            if (disposed) throw new ObjectDisposedException("Sub2QuotaApi");
            if (transportDirty) {
                var previous = client;
                client = CreateClient();
                transportDirty = false;
                previous.Dispose();
            }
            return client;
        }
    }

    internal bool HasSession() { return !String.IsNullOrEmpty(loadRefresh()); }

    internal sealed class SessionReply
    {
        public string access_token { get; set; }
        public string refresh_token { get; set; }
        public int expires_in { get; set; }
        public bool requires_2fa { get; set; }
        public string temp_token { get; set; }
    }

    public sealed class LastUpstreamAccount
    {
        public bool has_usage { get; set; }
        public string public_alias { get; set; }
    }

    public sealed class BudgetReply
    {
        public Balance balance { get; set; }
        public LastUpstreamAccount last_upstream_account { get; set; }
    }

    public sealed class DeviceBudget
    {
        public Dictionary<string,long> key_available {get;set;}
        public DevicePolicy policy {get;set;}
    }

    public sealed class DevicePolicy { public long reservation {get;set;} }

    public sealed class Balance
    {
        public long? limit { get; set; }
        public long? used { get; set; }
        public long? inflight { get; set; }
        public long? available { get; set; }
        public long? reserved { get; set; }
        public long? frozen { get; set; }
        public string starts_at { get; set; }
        public string ends_at { get; set; }
    }

    public sealed class Envelope<T>
    {
        public int code { get; set; }
        public T data { get; set; }
    }

    internal async Task<string> SignInAsync(string email, string password, CancellationToken cancellation)
    {
        await session.WaitAsync(cancellation);
        try {
            var reply = await Send<SessionReply>(HttpMethod.Post, "/auth/login",
                new { email = email, password = password }, null, false, cancellation);
            if (reply.requires_2fa) {
                if (String.IsNullOrWhiteSpace(reply.temp_token)) throw new InvalidOperationException("Missing Switchbox MFA challenge.");
                return reply.temp_token;
            }
            cancellation.ThrowIfCancellationRequested();
            Accept(reply);
            pendingDevices.Clear();
            return null;
        } finally { session.Release(); }
    }

    internal async Task CompleteSignInAsync(string challenge, string code, CancellationToken cancellation)
    {
        await session.WaitAsync(cancellation);
        try {
            var reply = await Send<SessionReply>(HttpMethod.Post, "/auth/login/2fa",
                new { temp_token = challenge, totp_code = code }, null, false, cancellation);
            cancellation.ThrowIfCancellationRequested();
            Accept(reply);
            pendingDevices.Clear();
        } finally { session.Release(); }
    }

    internal async Task ForgetAsync(CancellationToken cancellation, Action clearBindings)
    {
        await session.WaitAsync(cancellation);
        try {
            var refresh = loadRefresh();
            saveRefresh(null);
            access = null;
            pendingDevices.Clear();
            clearBindings();
            if (!String.IsNullOrEmpty(refresh)) {
                try { await Send<object>(HttpMethod.Post, "/auth/logout",
                    new { refresh_token = refresh }, null, true, cancellation); }
                catch (HttpRequestException) {}
                catch (QuotaAuthException) {}
                catch (TaskCanceledException) {}
                catch (ObjectDisposedException) {}
            }
        } finally { session.Release(); }
    }

    internal async Task<QuotaResult> ReadAsync(CancellationToken cancellation)
    {
        await session.WaitAsync(cancellation);
        try {
            try {
                if (access == null || DateTimeOffset.UtcNow >= refreshAt)
                    await RenewAsync(cancellation);
                return await ReadBudgetAsync(cancellation);
            } catch (QuotaAuthException e) {
                if (e.Unbound || access == null) throw;
                access = null;
            }
            await RenewAsync(cancellation);
            return await ReadBudgetAsync(cancellation);
        } finally { session.Release(); }
    }

    public sealed class CodexKey
    {
        public long id {get;set;}
        public string name {get;set;}
        public long user_id {get;set;}
        public string key {get;set;}
        public string status {get;set;}
        public CodexGroup group {get;set;}
    }

    public sealed class CodexGroup {
        public long id {get;set;}
        public string name {get;set;}
        public string status {get;set;}
        public string platform {get;set;}
    }

    internal sealed class CodexOption
    {
        internal readonly long Id;
        internal readonly bool CreatesDevice;
        internal int CreatedDeviceId;
        public string Name {get;private set;}
        internal CodexOption(long id,string name,bool createsDevice){Id=id;Name=name;CreatesDevice=createsDevice;}
    }

    internal async Task<int> ResolveCodexDeviceAsync(CodexOption option,CancellationToken cancellation)
    {
        if(!option.CreatesDevice)return (int)option.Id;
        if(option.CreatedDeviceId==0)option.CreatedDeviceId=await CreateCodexDeviceAsync(option.Id,cancellation);
        return option.CreatedDeviceId;
    }

    internal async Task<int> CreateCodexDeviceAsync(long group,CancellationToken cancellation)
    {
        await session.WaitAsync(cancellation);
        try {
            if(access==null||DateTimeOffset.UtcNow>=refreshAt)await RenewAsync(cancellation);
            string operation;
            if(!pendingDevices.TryGetValue(group,out operation))pendingDevices[group]=operation=Guid.NewGuid().ToString("N");
            var device=await Send<CodexKey>(HttpMethod.Post,"/keys/codex-devices",new {group_id=group},access,false,cancellation,operation);
            if(device.id<=0||device.id>Int32.MaxValue)throw new InvalidOperationException("Invalid Codex device.");
            pendingDevices.Remove(group);
            return (int)device.id;
        } finally {session.Release();}
    }

    internal async Task<string> ReadCodexKeyAsync(int id,CancellationToken cancellation,long expectedMember=0)
    {
        await session.WaitAsync(cancellation);
        try {
            if(access==null||DateTimeOffset.UtcNow>=refreshAt)await RenewAsync(cancellation);
            var result=await Send<CodexKey>(HttpMethod.Get,"/keys/"+id.ToString(CultureInfo.InvariantCulture),
                null,access,false,cancellation);
            if(expectedMember>0 && result.user_id!=expectedMember)throw new CodexMemberMismatchException();
            if(result.id!=id||result.status!="active"||result.group==null||
               result.group.status!="active"||result.group.platform!="openai"||!QuotaApi.IsValidKey(result.key))
                throw new CodexDeviceUnavailableException();
            return result.key;
        } finally {session.Release();}
    }

    public sealed class CodexKeyPage
    {
        public CodexKey[] items {get;set;}
        public int pages {get;set;}
    }

    // Older assistant versions saved the key value. Locate that binding under
    // the currently authenticated member before migrating it to an ID.
    internal async Task<int> FindCodexKeyIdAsync(string oldKey,CancellationToken cancellation)
    {
        if(!QuotaApi.IsValidKey(oldKey))return 0;
        await session.WaitAsync(cancellation);
        try {
            if(access==null||DateTimeOffset.UtcNow>=refreshAt)await RenewAsync(cancellation);
            int page=1;
            CodexKeyPage result;
            do {
                string route="/keys?page_size=100&page="+page.ToString(CultureInfo.InvariantCulture);
                result=await Send<CodexKeyPage>(HttpMethod.Get,route,null,access,false,cancellation);
                foreach(var candidate in result.items??new CodexKey[0]) {
                    if(candidate.id>0 && candidate.id<=Int32.MaxValue && candidate.status=="active" &&
                        candidate.group!=null && candidate.group.platform=="openai" &&
                        String.Equals(candidate.key,oldKey,StringComparison.Ordinal))return (int)candidate.id;
                }
            } while(++page<=result.pages);
            return 0;
        } finally {session.Release();}
    }

    internal async Task<CodexOption[]> CodexOptionsAsync(CancellationToken cancellation)
    {
        await session.WaitAsync(cancellation);
        try {
            if(access==null||DateTimeOffset.UtcNow>=refreshAt)await RenewAsync(cancellation);
            var devices=new List<CodexOption>();
            for(int page=1;;page++) {
                var result=await Send<CodexKeyPage>(HttpMethod.Get,
                    "/keys/codex-devices?page_size=100&page="+page.ToString(CultureInfo.InvariantCulture),
                    null,access,false,cancellation);
                foreach(var item in result.items??new CodexKey[0]) {
                    if(item.id<=0||item.id>Int32.MaxValue)continue;
                    devices.Add(new CodexOption(item.id,(item.name??"Codex")+" #"+item.id,false));
                }
                if(page>=result.pages)break;
            }
            if(devices.Count>0) {
                var budget=await Send<DeviceBudget>(HttpMethod.Get,"/team-budget",null,access,true,cancellation);
                if(budget!=null&&budget.policy!=null&&budget.key_available!=null) {
                    devices.RemoveAll(device=>{
                        long available;
                        return budget.key_available.TryGetValue(device.Id.ToString(CultureInfo.InvariantCulture),out available)
                            && available<budget.policy.reservation;
                    });
                    if(devices.Count==0)throw new CodexDeviceAllowanceException();
                }
                return devices.ToArray();
            }
            var groups=await Send<CodexGroup[]>(HttpMethod.Get,"/groups/available",null,access,false,cancellation);
            var options=new List<CodexOption>();
            foreach(var group in groups)
                if(group.id>0&&group.status=="active"&&group.platform=="openai")
                    options.Add(new CodexOption(group.id,group.name,true));
            return options.ToArray();
        } finally {session.Release();}
    }

    private async Task RenewAsync(CancellationToken cancellation)
    {
        var refresh = loadRefresh();
        if (String.IsNullOrEmpty(refresh)) throw new QuotaAuthException(false);
        access = null;
        Accept(await Send<SessionReply>(HttpMethod.Post, "/auth/refresh",
            new { refresh_token = refresh }, null, false, cancellation));
    }

    private void Accept(SessionReply reply)
    {
        if (String.IsNullOrWhiteSpace(reply.access_token) || String.IsNullOrWhiteSpace(reply.refresh_token) || reply.expires_in <= 0)
            throw new InvalidOperationException("Invalid Switchbox session.");
        saveRefresh(reply.refresh_token);
        access = reply.access_token;
        refreshAt = DateTimeOffset.UtcNow.AddSeconds(Math.Max(1, reply.expires_in - 30));
    }

    private bool legacyBudgetEndpoint;

    private async Task<QuotaResult> ReadBudgetAsync(CancellationToken cancellation)
    {
        BudgetReply reply = null;
        if (!legacyBudgetEndpoint)
        {
            reply = await Send<BudgetReply>(HttpMethod.Get, "/team-budget/balance", null, access, true, cancellation);
            if (reply == null)
            {
                reply = await Send<BudgetReply>(HttpMethod.Get, "/team-budget", null, access, true, cancellation);
                if (reply != null) legacyBudgetEndpoint = true;
            }
        }
        else
        {
            reply = await Send<BudgetReply>(HttpMethod.Get, "/team-budget", null, access, true, cancellation);
        }
        return MakeQuotaWithUpstream(reply == null ? null : reply.balance, reply == null ? null : reply.last_upstream_account);
    }

    private async Task<T> Send<T>(HttpMethod method, string path, object body, string bearer,
                                  bool optional, CancellationToken cancellation,string operation=null) where T : class
    {
        bool canFallbackRead = method == HttpMethod.Get && createFallbackReadHandler != null &&
                               WinHttpReadHandler.IsAllowedReadPath("/api/v1" + path.Split('?')[0]);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            HttpClient activeClient = null;
            bool disposeClient = false;
            try
            {
                if (attempt == 0) {
                    activeClient = GetTransport();
                } else {
                    activeClient = new HttpClient(createFallbackReadHandler()) { Timeout = TimeSpan.FromSeconds(10) };
                    disposeClient = true;
                }
                using (var request = new HttpRequestMessage(method, origin + "/api/v1" + path))
                {
                    var serializer = new JavaScriptSerializer();
                    if (body != null) request.Content = new StringContent(serializer.Serialize(body), Encoding.UTF8, "application/json");
                    if (bearer != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                    if (operation != null) request.Headers.Add("Idempotency-Key",operation);
                    request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
                    using (var response = await activeClient.SendAsync(request, cancellation))
                    {
                        if (optional && (path == "/team-budget" || path == "/team-budget/balance") && response.StatusCode == HttpStatusCode.NotFound) return null;
                        if (typeof(T)==typeof(CodexKey) && method==HttpMethod.Get && path.StartsWith("/keys/",StringComparison.Ordinal) &&
                            (response.StatusCode==HttpStatusCode.NotFound||response.StatusCode==HttpStatusCode.Forbidden))
                            throw new CodexDeviceUnavailableException();
                        if (path.StartsWith("/keys/",StringComparison.Ordinal) &&
                            (response.StatusCode == HttpStatusCode.Forbidden ||
                             (response.StatusCode == HttpStatusCode.NotFound && path != "/keys/codex-devices")))
                            throw new CodexSetupException("当前成员无法使用这个设备密钥或 GPT 分组。请联系管理员核对。");
                        if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                            throw new QuotaAuthException(response.StatusCode == HttpStatusCode.Forbidden);
                        response.EnsureSuccessStatusCode();
                        if (optional && path == "/auth/logout") return null;
                        var json = await response.Content.ReadAsStringAsync();
                        var value = serializer.Deserialize<Envelope<T>>(json);
                        if (value == null || value.code != 0 || value.data == null)
                            throw new InvalidOperationException("Invalid Switchbox response.");
                        return value.data;
                    }
                }
            }
            catch (Exception error)
            {
                cancellation.ThrowIfCancellationRequested();
                bool blocked;
                CpaTransport.Failure(error, out blocked);
                if (!canFallbackRead || attempt > 0 || blocked || !(error is HttpRequestException || error is OperationCanceledException))
                    throw;
            }
            finally
            {
                if (disposeClient && activeClient != null) activeClient.Dispose();
            }
        }
        throw new InvalidOperationException("Unreachable");
    }

    internal static QuotaResult MakeQuota(Balance balance)
    {
        return MakeQuotaWithUpstream(balance, null);
    }

    internal static QuotaResult MakeQuotaWithUpstream(Balance balance, LastUpstreamAccount lastUpstream)
    {
        string timestamp = DateTimeOffset.Now.ToString("o");
        var account = new QuotaAccount {
            alias = "sub2-personal-budget", displayName = "Switchbox 个人额度", supported = true,
            availabilityKnown = true, available = true, lastSuccessAt = timestamp, personalQuota = true,
            teamLastUpstream = lastUpstream
        };
        if (balance == null) {
            account.quotaNote = "尚未分配额度，请联系管理员。";
        } else {
            DateTimeOffset start, end;
            if (!balance.limit.HasValue || !balance.available.HasValue || !balance.reserved.HasValue || !balance.frozen.HasValue ||
                balance.limit < 0 || balance.frozen < 0 || balance.reserved < 0 ||
                !DateTimeOffset.TryParse(balance.starts_at, CultureInfo.InvariantCulture, DateTimeStyles.None, out start) ||
                !DateTimeOffset.TryParse(balance.ends_at, CultureInfo.InvariantCulture, DateTimeStyles.None, out end) || start >= end)
                throw new InvalidOperationException("Invalid Switchbox quota.");
            account.teamBalance = balance;
            account.quotaPeriod = (end - start) == TimeSpan.FromDays(7) ? "个人周额度" : "个人周期额度";
            if (balance.limit > 0) {
                account.weekly = new QuotaWindow {
                    remainingPercent = (double)Math.Floor(Math.Max(0m, Math.Min(100m,
                        100m * balance.available.Value / balance.limit.Value))),
                    resetAt = balance.ends_at
                };
            }
            var notes = new List<string>();
            if (balance.limit == 0) notes.Add("本周期未分配额度");
            if (balance.frozen > 0) notes.Add("部分额度待核对");
            if (balance.reserved > 0) notes.Add("有请求正在结算");
            if (balance.limit > 0 && balance.available <= 0) notes.Insert(0,"当前可用额度不足");
            account.quotaNote = String.Join(" · ", notes.ToArray());
        }
        return new QuotaResult { accounts = new List<QuotaAccount> { account }, refreshStatus = "success" };
    }

    public void Dispose()
    {
        lock (transportLock) {
            if (disposed) return;
            disposed = true;
            client.Dispose();
        }
        // Awaiters still release the gate while cancellation unwinds. It uses
        // only managed state because no caller requests AvailableWaitHandle.
    }

    internal static string ParseWindowsVersion(string locationOrFilename)
    {
        if (String.IsNullOrWhiteSpace(locationOrFilename)) return null;
        var match = System.Text.RegularExpressions.Regex.Match(
            locationOrFilename,
            @"SwitchboxQuota-([0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.]+)?)\.exe",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static int[] NumericVersionParts(string version)
    {
        if (String.IsNullOrWhiteSpace(version)) return null;
        string trimmed = version.Trim();
        if (trimmed.StartsWith("v", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed.Substring(1);
        int dash = trimmed.IndexOf('-');
        if (dash >= 0) trimmed = trimmed.Substring(0, dash);
        string[] raw = trimmed.Split('.');
        if (raw.Length < 3) return null;
        int major, minor, patch;
        if (!Int32.TryParse(raw[0], NumberStyles.None, CultureInfo.InvariantCulture, out major) ||
            !Int32.TryParse(raw[1], NumberStyles.None, CultureInfo.InvariantCulture, out minor) ||
            !Int32.TryParse(raw[2], NumberStyles.None, CultureInfo.InvariantCulture, out patch))
            return null;
        return new[] { major, minor, patch };
    }

    internal static bool IsNewerVersion(string candidate, string current)
    {
        int[] a = NumericVersionParts(candidate);
        int[] b = NumericVersionParts(current);
        if (a == null || b == null) return false;
        for (int i = 0; i < 3; i++) {
            if (a[i] != b[i]) return a[i] > b[i];
        }
        return false;
    }

    internal async Task<string> LatestWindowsVersionAsync(CancellationToken cancellation)
    {
        await session.WaitAsync(cancellation);
        try {
            try {
                if (access == null || DateTimeOffset.UtcNow >= refreshAt)
                    await RenewAsync(cancellation);
                return await ProbeLatestWindowsVersionAsync(cancellation);
            } catch (QuotaAuthException e) {
                if (e.Unbound || access == null) throw;
                access = null;
            }
            await RenewAsync(cancellation);
            return await ProbeLatestWindowsVersionAsync(cancellation);
        } finally { session.Release(); }
    }

    private async Task<string> ProbeLatestWindowsVersionAsync(CancellationToken cancellation)
    {
        string token = access;
        if (String.IsNullOrEmpty(token)) throw new QuotaAuthException(false);
        using (var request = new HttpRequestMessage(HttpMethod.Get, origin + "/downloads/SwitchboxQuota-0.1.21-beta.exe")) {
            request.Headers.TryAddWithoutValidation("Cookie", "sb_dl_token=" + token);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            using (var response = await GetTransport().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation)) {
                int code = (int)response.StatusCode;
                if (code == 301 || code == 302 || code == 307 || code == 308) {
                    var location = response.Headers.Location;
                    return location == null ? null : ParseWindowsVersion(location.ToString());
                }
                if (code == 404 || code == 503) return null;
                if (code == 401) throw new QuotaAuthException(false);
                if (code == 403) throw new QuotaAuthException(true);
                response.EnsureSuccessStatusCode();
                return null;
            }
        }
    }

    internal async Task<string> DownloadLatestWindowsAsync(string destinationPath, string expectedVersion, Action<int> onProgress, CancellationToken cancellation)
    {
        await session.WaitAsync(cancellation);
        try {
            try {
                if (access == null || DateTimeOffset.UtcNow >= refreshAt)
                    await RenewAsync(cancellation);
                return await ProbeAndDownloadLatestWindowsAsync(destinationPath, expectedVersion, onProgress, cancellation);
            } catch (QuotaAuthException e) {
                if (e.Unbound || access == null) throw;
                access = null;
            }
            await RenewAsync(cancellation);
            return await ProbeAndDownloadLatestWindowsAsync(destinationPath, expectedVersion, onProgress, cancellation);
        } finally { session.Release(); }
    }

    private async Task<string> ProbeAndDownloadLatestWindowsAsync(string destinationPath, string expectedVersion, Action<int> onProgress, CancellationToken cancellation)
    {
        string token = access;
        if (String.IsNullOrEmpty(token)) throw new QuotaAuthException(false);
        Uri baseUri = new Uri(origin + "/");
        Uri targetUri;
        string parsedVersion;

        using (var probe = new HttpRequestMessage(HttpMethod.Get, origin + "/downloads/SwitchboxQuota-0.1.21-beta.exe")) {
            probe.Headers.TryAddWithoutValidation("Cookie", "sb_dl_token=" + token);
            probe.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            using (var response = await GetTransport().SendAsync(probe, HttpCompletionOption.ResponseHeadersRead, cancellation)) {
                int code = (int)response.StatusCode;
                if (code == 401) throw new QuotaAuthException(false);
                if (code == 403) throw new QuotaAuthException(true);
                if (code != 301 && code != 302 && code != 307 && code != 308)
                    throw new HttpRequestException("更新入口未返回下载地址（HTTP " + code + "）");
                var location = response.Headers.Location;
                if (location == null) throw new HttpRequestException("更新入口缺少下载地址");
                targetUri = location.IsAbsoluteUri ? location : new Uri(baseUri, location);
                if (!String.Equals(targetUri.Scheme, baseUri.Scheme, StringComparison.OrdinalIgnoreCase) ||
                    !String.Equals(targetUri.Host, baseUri.Host, StringComparison.OrdinalIgnoreCase) ||
                    targetUri.Port != baseUri.Port) {
                    throw new InvalidOperationException("更新下载地址与当前服务域名不一致，已拒绝下载。");
                }
                parsedVersion = ParseWindowsVersion(targetUri.ToString()) ?? expectedVersion;
            }
        }

        using (var downloadClient = new HttpClient(createHandler()) { Timeout = TimeSpan.FromMinutes(5) })
        using (var request = new HttpRequestMessage(HttpMethod.Get, targetUri)) {
            request.Headers.TryAddWithoutValidation("Cookie", "sb_dl_token=" + token);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            using (var response = await downloadClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation)) {
                int code = (int)response.StatusCode;
                if (code == 401) throw new QuotaAuthException(false);
                if (code == 403) throw new QuotaAuthException(true);
                if (code >= 300 && code < 400) throw new HttpRequestException("更新文件返回意外跳转（HTTP " + code + "）");
                response.EnsureSuccessStatusCode();
                long? totalBytes = response.Content.Headers.ContentLength;
                long copied = 0;
                int lastPercent = -1;
                using (var source = await response.Content.ReadAsStreamAsync())
                using (var target = new System.IO.FileStream(destinationPath, System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.None, 65536, true)) {
                    byte[] buffer = new byte[65536];
                    int read;
                    while ((read = await source.ReadAsync(buffer, 0, buffer.Length, cancellation)) > 0) {
                        await target.WriteAsync(buffer, 0, read, cancellation);
                        copied += read;
                        if (onProgress != null && totalBytes.HasValue && totalBytes.Value > 0) {
                            int pct = (int)Math.Min(100, (copied * 100L) / totalBytes.Value);
                            if (pct != lastPercent) {
                                lastPercent = pct;
                                onProgress(pct);
                            }
                        }
                    }
                    await target.FlushAsync(cancellation);
                }
                if (totalBytes.HasValue && totalBytes.Value > 0 && copied != totalBytes.Value) {
                    throw new System.IO.InvalidDataException("更新文件下载不完整，请重试。");
                }
            }
        }
        return parsedVersion;
    }
}
