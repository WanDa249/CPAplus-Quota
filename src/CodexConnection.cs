using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

internal sealed class CodexSetupException : Exception
{
    internal CodexSetupException(string message) : base(message) {}
}

internal sealed partial class CodexConnection
{
    private const string Profile = "sub2-team";
    private const string Owner = "# Managed by Sub2 Windows assistant";
    internal static string Credential(string origin) { return (Brand.CpaOnly ? "CPAplus/Codex/" : "Sub2/Codex/") + ServiceEndpoint.Normalize(origin); }
    private readonly string config;
    private readonly string catalog;
    private readonly string home;
    private readonly string origin;
    internal string LaunchOrigin {get;private set;}
    internal Action<string> CatalogProgress {get;set;}

    internal CodexConnection(string directory, string origin)
    {
        home = Path.GetFullPath(directory);
        this.origin = ServiceEndpoint.Normalize(origin);
        LaunchOrigin=this.origin;
        config = Path.Combine(home, Profile + ".config.toml");
        catalog = Path.Combine(home, Profile + ".models.json");
    }

    internal static int ParseRequest(string value)
    {
        var match = Regex.Match(value ?? "", @"\Asub2-codex://configure/([1-9][0-9]{0,9})\z", RegexOptions.CultureInvariant);
        int id;
        return match.Success && Int32.TryParse(match.Groups[1].Value, out id) ? id : 0;
    }

#if QUOTA_FIXTURE
    internal static readonly string Scheme="sub2-codex-fixture-"+Environment.GetEnvironmentVariable("QUOTA_FIXTURE_ID");
#else
    internal const string Scheme="sub2-codex";
#endif
    private static readonly Regex BoundLink = new Regex(
        @"\A"+Regex.Escape(Scheme)+@"://connect/([1-9][0-9]{0,9})/([1-9][0-9]{0,15})\?site=([^&#]{1,1024})\z",
        RegexOptions.CultureInvariant);

    internal static bool IsBoundLink(string value)
    {
        var match=BoundLink.Match(value??"");
        if(!match.Success)return false;
        string origin=Uri.UnescapeDataString(match.Groups[3].Value);
        try {return String.Equals(ServiceEndpoint.Normalize(origin),origin,StringComparison.Ordinal);}
        catch(ArgumentException){return false;}
    }

    internal static bool ParseBoundRequest(string value,string expectedOrigin,out int id,out long member)
    {
        id=0; member=0;
        var match=BoundLink.Match(value??"");
        return match.Success && Int32.TryParse(match.Groups[1].Value,out id) && Int64.TryParse(match.Groups[2].Value,out member)
            && String.Equals(Uri.UnescapeDataString(match.Groups[3].Value),expectedOrigin,StringComparison.Ordinal);
    }

    internal static void Register(string exe)
    {
        if (Brand.CpaOnly) return;
        using (var registry = Registry.CurrentUser.CreateSubKey(@"Software\Classes\"+Scheme)) {
            string launch="\"" + exe + "\" --sub2-codex \"%1\"";
            using (var command = registry.CreateSubKey(@"shell\open\command"))
            {
                if (object.Equals(command.GetValue(""), launch) && object.Equals(registry.GetValue("URL Protocol"), ""))
                    return;
                command.SetValue("", launch);
                registry.SetValue("", "URL: Switchbox Codex setup");
                registry.SetValue("URL Protocol", "");
            }
        }
        SHChangeNotify(0x08000000,0,IntPtr.Zero,IntPtr.Zero); // SHCNE_ASSOCCHANGED
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint eventId,uint flags,IntPtr item1,IntPtr item2);

    internal static string Home()
    {
        // Both Official Codex, CPA Codex, and Switchbox Codex share ONE canonical ~/.codex history
        // using official model_provider = "openai" (Cockpit standard).
        return PersonalHome();
    }

    internal static string LegacyMemberHome()
    {
        return Path.Combine(Brand.LocalData, "Codex", "home");
    }

    internal static bool HasPendingHistory(string home)
    {
        return Directory.Exists(Path.Combine(home,"switchbox-history","pending"));
    }

    internal static string PersonalHome()
    {
        string custom = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (!String.IsNullOrEmpty(custom)) {
            if (!Path.IsPathRooted(custom)) throw new InvalidOperationException("Use an absolute CODEX_HOME.");
            return custom;
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
    }

    internal static string FindExecutable()
    {
        return FindExecutables().FirstOrDefault();
    }

    internal static IEnumerable<string> FindExecutables()
    {
        return FindExecutables(Environment.GetEnvironmentVariable("PATH"));
    }

    internal static IEnumerable<string> FindExecutables(string searchPath)
    {
        foreach(string folder in (searchPath ?? "").Split(Path.PathSeparator)) {
            string value = Environment.ExpandEnvironmentVariables(folder.Trim().Trim('"'));
            if(value.Length==0 || !Path.IsPathRooted(value))continue;
            var exe=Path.Combine(value,"codex.exe");
            if(File.Exists(exe))yield return exe;
        }
    }

    internal const string FallbackClientVersion = "0.178.0";

    internal static string ReadVersion(string exe)
    {
        var start = new ProcessStartInfo(exe, "--version") {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true
        };
        using(var process=Process.Start(start)){
            if(!process.WaitForExit(5000)) {
                process.Kill();
                throw new InvalidOperationException("Codex version check timed out.");
            }
            var match=Regex.Match(process.StandardOutput.ReadToEnd(),@"\bcodex-cli\s+([0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z]+(?:\.[0-9A-Za-z]+)*)?)");
            if(process.ExitCode!=0||!match.Success) throw new InvalidOperationException("Failed to identify the Codex executable.");
            return match.Groups[1].Value;
        }
    }

    internal static string ReadVersionOrFallback(string exe, bool allowFallback, out bool usedFallback)
    {
        usedFallback = false;
        if (String.IsNullOrEmpty(exe)) {
            if (allowFallback) { usedFallback = true; return FallbackClientVersion; }
            throw new InvalidOperationException("Codex CLI executable is required.");
        }
        try { return ReadVersion(exe); }
        catch (System.ComponentModel.Win32Exception error) {
            // Windows 10 MSIX conditional ACEs can deny direct CreateProcess on WindowsApps\...\codex.exe (Win32=5/1920).
            if (allowFallback && (error.NativeErrorCode == 5 || error.NativeErrorCode == 1920)) {
                usedFallback = true;
                return FallbackClientVersion;
            }
            throw;
        }
    }

    public sealed class Manifest { public Model[] models {get;set;} }
    public sealed class Model : OpenAIModel { public string slug {get;set;} }
    public sealed class OpenAIModelList { public OpenAIModel[] data {get;set;} }
    public class OpenAIModel
    {
        public string visibility {get;set;}
        public bool? supported_in_api {get;set;}
        public int? context_window {get;set;}
        public int? max_context_window {get;set;}
        public bool? use_responses_lite {get;set;}
        public bool? supports_reasoning_effort_updates {get;set;}
        public bool? supports_parallel_tool_calls {get;set;}
        public bool? supports_reasoning_summaries {get;set;}
        public bool? support_verbosity {get;set;}
        public SpeedTier[] service_tiers {get;set;}
        public string[] additional_speed_tiers {get;set;}
        public string[] experimental_supported_tools {get;set;}
        public string default_reasoning_level {get;set;}
        public Level[] supported_reasoning_levels {get;set;}
        public string id {get;set;}
        public string owned_by {get;set;}
        public string type {get;set;}
        public string display_name {get;set;}
        public string description {get;set;}
        public int? context_length {get;set;}
    }
    public sealed class CatalogError { public string code {get;set;} }

    internal static bool SupportsRemoteCatalog(string version)
    {
        // Always use the verified local model_catalog_json file written at launch.
        // Codex CLI >= 0.173 (including 0.177.4) returns an empty app-server model/list
        // when requires_openai_auth = false and only model_catalog_url is configured.
        return false;
    }

    internal Task<string> RefreshAsync(string key, string version, CancellationToken cancellation)
    {
        return FetchCatalogAsync(key,version,null,cancellation,null);
    }

    internal Task<string> RefreshAsync(string key,string version,HttpMessageHandler handler,CancellationToken cancellation)
    {
        return FetchCatalogAsync(key,version,handler,cancellation,null,handler);
    }

    internal Task<string> PrepareCatalogAsync(string key,string version,CancellationToken cancellation,Action<Action> deferWrite)
    {
        return FetchCatalogAsync(key,version,null,cancellation,deferWrite);
    }

    private static readonly object sharedTransportGate=new object();
    private static CpaTransport sharedTransport;
    private static bool sharedTransportProxy;

    internal static void ResetSharedTransport()
    {
        CpaTransport old;
        lock(sharedTransportGate) { old=sharedTransport; sharedTransport=null; }
        if(old!=null)old.Dispose();
    }

    private static CpaTransport AcquireSharedTransport()
    {
        bool useProxy=ServiceEndpoint.UseSystemProxy;
        CpaTransport old=null;
        CpaTransport current;
        lock(sharedTransportGate) {
            if(sharedTransport==null || sharedTransportProxy!=useProxy) {
                old=sharedTransport;
                sharedTransport=new CpaTransport();
                sharedTransportProxy=useProxy;
            }
            current=sharedTransport;
        }
        if(old!=null)old.Dispose();
        return current;
    }

    internal async Task<string> FetchCatalogAsync(string key,string version,HttpMessageHandler handler,CancellationToken cancellation,Action<Action> deferWrite,HttpMessageHandler alternate=null)
    {
        if(!QuotaApi.IsValidKey(key)||!Regex.IsMatch(version,@"\A[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z]+(?:\.[0-9A-Za-z]+)*)?\z"))
            throw new ArgumentException("Invalid Codex connection values.");
        CheckOwnership();
        string json;
        bool ownsClient=handler!=null || alternate!=null;
        CpaTransport client=ownsClient?new CpaTransport(handler,alternate):AcquireSharedTransport();
        try {
            using(var request=new HttpRequestMessage(HttpMethod.Get,origin+"/v1/models?client_version="+Uri.EscapeDataString(version))) {
                request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
                if(Brand.CpaOnly)request.Headers.Add("X-CPA-Model-Capabilities","1");
                request.Headers.CacheControl=new CacheControlHeaderValue { NoCache=true, NoStore=true };
                using(var reply=await client.SendAsync(request,cancellation,CatalogProgress)) {
                    json=await reply.Content.ReadAsStringAsync();
                    if(!reply.IsSuccessStatusCode)throw CatalogFailure(reply.StatusCode,json);
                    LaunchOrigin=client.ReadOrigin??origin;
                }
            }
        } finally { if(ownsClient)client.Dispose(); }
        cancellation.ThrowIfCancellationRequested();
        string defaultModel=null, catalogJson=null;
        if(Brand.CpaOnly) {
            await Task.Run(()=>BuildCatalog(json,out defaultModel,out catalogJson),cancellation);
            cancellation.ThrowIfCancellationRequested();
        } else NormalizeCatalog(json,Path.Combine(home,"models_cache.json"),out defaultModel,out catalogJson);
        if(deferWrite==null) SaveCatalog(catalogJson,defaultModel,version);
        else deferWrite(()=>SaveCatalog(catalogJson,defaultModel,version));
        return defaultModel;
    }

    private static bool IsCodexOpenAISlug(string id)
    {
        string lower = (id ?? "").ToLowerInvariant();
        if (lower.StartsWith("codex-auto-", StringComparison.Ordinal) ||
            lower.StartsWith("gpt-oss", StringComparison.Ordinal))
            return false;
        if (lower.Contains("-image") || lower.Contains("image-edit") ||
            lower.Contains("-audio") || lower.Contains("-realtime") ||
            lower.Contains("-tts") || lower.Contains("-transcribe") ||
            lower.Contains("-search") || lower.Contains("whisper") ||
            lower.Contains("embedding") || lower.Contains("moderation") ||
            lower.Contains("dall-e") || lower.Contains("sora") ||
            lower.Contains("-instruct") || lower.Contains("-deep-research") ||
            lower.Contains("-chat-") || lower.EndsWith("-chat", StringComparison.Ordinal))
            return false;
        return Regex.IsMatch(lower, @"\A(gpt-[5-9](?:\.[0-9]+)?(?:$|-)|gpt-4(?:\.[0-9]+|o)(?:$|-)|o[134](?:$|-)|codex-mini(?:$|-))", RegexOptions.CultureInvariant);
    }

    private static bool IsCodexOpenAIModel(OpenAIModel item, Dictionary<string, Dictionary<string, object>> officialIndex)
    {
        string id = item.id.Trim();
        if (!string.IsNullOrWhiteSpace(item.owned_by) &&
            !string.Equals(item.owned_by.Trim(), "openai", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.IsNullOrWhiteSpace(item.type)) {
            string t = item.type.Trim().ToLowerInvariant();
            if (t != "openai" && t != "codex" && !t.StartsWith("codex-", StringComparison.Ordinal))
                return false;
        }
        if (officialIndex != null && officialIndex.ContainsKey(id.ToLowerInvariant()))
            return true;
        return IsCodexOpenAISlug(id);
    }

    private static void ParseOpenAIVersion(string id, out int major, out int minor, out int tier)
    {
        string lower = (id ?? "").ToLowerInvariant();
        major = 0; minor = 0; tier = 3;
        var m = Regex.Match(lower, @"\Agpt-([0-9]+)(?:\.([0-9]+))?(?:-(.+))?\z", RegexOptions.CultureInvariant);
        if (m.Success) {
            Int32.TryParse(m.Groups[1].Value, out major);
            if (m.Groups[2].Success) Int32.TryParse(m.Groups[2].Value, out minor);
            string suffix = m.Groups[3].Success ? m.Groups[3].Value : "";
            if (suffix.Length == 0 || suffix == "astra" || suffix == "codex" || suffix == "pro") tier = 0;
            else if (suffix == "sol" || suffix == "terra" || suffix == "max" || suffix.Contains("codex-max")) tier = 1;
            else if (suffix == "luna" || suffix.Contains("mini") || suffix.Contains("spark") || suffix.Contains("nano")) tier = 2;
            else tier = 3;
            return;
        }
        if (lower.StartsWith("o4", StringComparison.Ordinal)) { major = 0; minor = 4; tier = lower.Contains("mini") ? 2 : 0; }
        else if (lower.StartsWith("o3", StringComparison.Ordinal)) { major = 0; minor = 3; tier = lower.Contains("mini") ? 2 : 0; }
        else if (lower.StartsWith("o1", StringComparison.Ordinal)) { major = 0; minor = 1; tier = lower.Contains("mini") ? 2 : 0; }
        else if (lower.StartsWith("codex", StringComparison.Ordinal)) { major = 0; minor = 0; tier = 2; }
    }

    private static string FormatOpenAIDisplayName(string slug)
    {
        if (string.IsNullOrEmpty(slug) || !slug.StartsWith("gpt-", StringComparison.OrdinalIgnoreCase))
            return slug;
        string[] parts = slug.Split('-');
        for (int i = 0; i < parts.Length; i++) {
            string p = parts[i];
            if (p.Length == 0) continue;
            if (i == 0 && string.Equals(p, "gpt", StringComparison.OrdinalIgnoreCase)) parts[i] = "GPT";
            else if (p[0] >= 'a' && p[0] <= 'z') parts[i] = Char.ToUpperInvariant(p[0]) + p.Substring(1);
        }
        return string.Join("-", parts);
    }

    private static Dictionary<string, Dictionary<string, object>> LoadOfficialCatalogIndex(string path)
    {
        var index = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(path)) return index;
        try {
            if (!File.Exists(path)) return index;
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return index;
            if (new FileInfo(path).Length > 16 * 1024 * 1024) return index;
            string raw = File.ReadAllText(path, Encoding.UTF8);
            var serializer = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
            var doc = serializer.Deserialize<Dictionary<string, object>>(raw);
            var list = doc != null && doc.ContainsKey("models") ? doc["models"] as System.Collections.ArrayList : null;
            if (list == null) return index;
            foreach (object entry in list) {
                var dict = entry as Dictionary<string, object>;
                if (dict == null || !dict.ContainsKey("slug") || dict["slug"] == null) continue;
                string slug = Convert.ToString(dict["slug"]).Trim();
                if (!Regex.IsMatch(slug, @"\A[A-Za-z0-9._:/-]{1,128}\z")) continue;
                if (!index.ContainsKey(slug)) index[slug] = dict;
            }
        } catch {
            index.Clear();
        }
        return index;
    }

    internal static void NormalizeCatalog(string json, out string defaultModel, out string catalogJson)
    {
        NormalizeCatalog(json, null, out defaultModel, out catalogJson);
    }

    internal static void NormalizeCatalog(string json, string officialCachePath, out string defaultModel, out string catalogJson, Selection selection = null)
    {
        var serializer = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
        var manifest = serializer.Deserialize<Manifest>(json);
        var models = manifest == null ? null : manifest.models;
        if (models != null && !Brand.CpaOnly) {
            var valid = models.Where(m => m != null && m.slug != null &&
                Regex.IsMatch(m.slug, @"\A[A-Za-z0-9._:/-]{1,128}\z") &&
                (m.visibility == null || m.visibility == "list") &&
                m.supported_in_api != false).ToArray();
            var model = valid.FirstOrDefault();
            if (model == null)
                throw new CodexSetupException("团队 GPT 分组当前没有可用模型。请联系管理员检查上游是否可用。");
            catalogJson = json;
            if (valid.Length != models.Length) {
                var rawDoc = serializer.Deserialize<Dictionary<string, object>>(json);
                var rawList = rawDoc != null && rawDoc.ContainsKey("models") ? rawDoc["models"] as System.Collections.ArrayList : null;
                if (rawList != null) {
                    var filtered = new System.Collections.ArrayList();
                    foreach (object entry in rawList) {
                        var dict = entry as Dictionary<string, object>;
                        if (dict == null) continue;
                        string slug = dict.ContainsKey("slug") ? Convert.ToString(dict["slug"]) : null;
                        string vis = dict.ContainsKey("visibility") && dict["visibility"] != null ? Convert.ToString(dict["visibility"]) : null;
                        bool apiOk = !dict.ContainsKey("supported_in_api") || dict["supported_in_api"] == null || !Equals(dict["supported_in_api"], false);
                        if (slug != null && Regex.IsMatch(slug, @"\A[A-Za-z0-9._:/-]{1,128}\z") && (vis == null || vis == "list") && apiOk)
                            filtered.Add(dict);
                    }
                    rawDoc["models"] = filtered;
                    catalogJson = serializer.Serialize(rawDoc);
                }
            }
            defaultModel = model.slug;
            return;
        }
        var officialIndex = LoadOfficialCatalogIndex(officialCachePath);
        int maxOfficialMajor = 0, maxOfficialMinor = 0;
        foreach (string officialSlug in officialIndex.Keys) {
            int omaj, omin, otier;
            ParseOpenAIVersion(officialSlug, out omaj, out omin, out otier);
            if (omaj > maxOfficialMajor || (omaj == maxOfficialMajor && omin > maxOfficialMinor)) {
                maxOfficialMajor = omaj;
                maxOfficialMinor = omin;
            }
        }

        var openAi = models == null ? serializer.Deserialize<OpenAIModelList>(json) : new OpenAIModelList { data = models };
        if (models != null) foreach (var m in models) if (m != null) m.id = m.slug;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<OpenAIModel>();
        if (openAi != null && openAi.data != null) {
            foreach (var item in openAi.data) {
                string id = item == null || item.id == null ? null : item.id.Trim();
                if (id != null && Regex.IsMatch(id, @"\A[A-Za-z0-9._:/-]{1,128}\z") &&
                    (!Brand.CpaOnly || (item.supported_in_api != false && (item.visibility == null || item.visibility == "list") &&
                        !id.StartsWith("codex-auto-", StringComparison.OrdinalIgnoreCase))) &&
                    IsCodexOpenAIModel(item, officialIndex) && seen.Add(id))
                    items.Add(item);
            }
        }
        if (items.Count == 0)
            throw new CodexSetupException(Brand.CpaOnly
                ? "CPA 服务当前没有可用的 OpenAI / Codex 模型。请检查绑定账号或服务端模型配置。"
                : "团队 GPT 分组当前没有可用模型。请联系管理员检查上游是否可用。");
        var built = new List<Tuple<Dictionary<string, object>, string, bool, int, int, int, int, Tuple<int>>>(items.Count);
        for (int i = 0; i < items.Count; i++) {
            var item = items[i];
            string slug = item.id.Trim();
            int maj, min, tier;
            ParseOpenAIVersion(slug, out maj, out min, out tier);
            Dictionary<string, object> officialEntry;
            Dictionary<string, object> descriptor;
            int groupRank;
            int officialPriority = 10000;
            bool isListed;
            bool cached = officialIndex.TryGetValue(slug, out officialEntry);
            if (Brand.CpaOnly && cached && ((officialEntry.ContainsKey("visibility") && !Equals(officialEntry["visibility"],"list")) ||
                (officialEntry.ContainsKey("supported_in_api") && Equals(officialEntry["supported_in_api"],false)))) continue;
            if (cached && !Brand.CpaOnly) {
                descriptor = new Dictionary<string, object>(officialEntry);
                descriptor["slug"] = slug;
                descriptor["supported_in_api"] = true;
                string vis = descriptor.ContainsKey("visibility") && descriptor["visibility"] != null ? Convert.ToString(descriptor["visibility"]) : "list";
                isListed = string.Equals(vis, "list", StringComparison.OrdinalIgnoreCase);
                if (descriptor.ContainsKey("priority") && descriptor["priority"] != null) {
                    int p;
                    if (Int32.TryParse(Convert.ToString(descriptor["priority"]), out p)) officialPriority = p;
                }
                groupRank = 1;
            } else {
                string displayName = !string.IsNullOrWhiteSpace(item.display_name) ? item.display_name.Trim() : FormatOpenAIDisplayName(slug);
                string description = !string.IsNullOrWhiteSpace(item.description) ? item.description.Trim() : "OpenAI Codex model.";
                int contextWindow = (item.context_length.HasValue && item.context_length.Value > 0) ? item.context_length.Value : 272000;
                descriptor = new Dictionary<string, object> {
                    { "slug", slug },
                    { "display_name", displayName },
                    { "description", description },
                    { "default_reasoning_level", "medium" },
                    { "supported_reasoning_levels", new object[] {
                        new Dictionary<string, object> { { "effort", "low" }, { "description", "Fast responses with lighter reasoning" } },
                        new Dictionary<string, object> { { "effort", "medium" }, { "description", "Balances speed and reasoning depth for everyday tasks" } },
                        new Dictionary<string, object> { { "effort", "high" }, { "description", "Greater reasoning depth for complex problems" } },
                        new Dictionary<string, object> { { "effort", "xhigh" }, { "description", "Extra high reasoning depth for complex problems" } }
                    } },
                    { "shell_type", "shell_command" },
                    { "visibility", "list" },
                    { "supported_in_api", true },
                    { "priority", i + 1 },
                    { "base_instructions", "" },
                    { "model_messages", new Dictionary<string, object> {
                        { "instructions_template", "" },
                        { "instructions_variables", new Dictionary<string, object>() }
                    } },
                    { "supports_reasoning_summaries", true },
                    { "support_verbosity", true },
                    { "truncation_policy", new Dictionary<string, object> { { "mode", "bytes" }, { "limit", 10000 } } },
                    { "supports_parallel_tool_calls", true },
                    { "experimental_supported_tools", new object[0] },
                    { "context_window", contextWindow },
                    { "effective_context_window_percent", 95 },
                    { "input_modalities", new object[] { "text", "image" } }
                };
                isListed = true;
                bool newerThanOfficial = officialIndex.Count > 0 && (maj > maxOfficialMajor || (maj == maxOfficialMajor && min > maxOfficialMinor));
                groupRank = newerThanOfficial ? 0 : 2;
            }
            if (Brand.CpaOnly) {
                if (cached) {
                    foreach (var pair in officialEntry) if (pair.Value != null) descriptor[pair.Key] = pair.Value;
                    descriptor["slug"] = slug;
                    groupRank = 1;
                    if (officialEntry.ContainsKey("priority") && officialEntry["priority"] is int) officialPriority = (int)officialEntry["priority"];
                }
                string source = MergeCapabilities(item, descriptor, officialEntry, serializer);
                if (selection != null) selection.Sources[slug] = source;
            }
            built.Add(Tuple.Create(descriptor, slug, isListed, groupRank, officialPriority, -maj, -min, (tier << 16) + i));
        }
        var sorted = built
            .OrderBy(x => x.Item4)
            .ThenBy(x => x.Item5)
            .ThenBy(x => x.Item6)
            .ThenBy(x => x.Item7)
            .ThenBy(x => x.Rest.Item1)
            .ToList();
        var synthesized = new List<Dictionary<string, object>>(sorted.Count);
        string chosen = null;
        for (int i = 0; i < sorted.Count; i++) {
            var entry = sorted[i];
            entry.Item1["priority"] = i + 1;
            synthesized.Add(entry.Item1);
            if (chosen == null && entry.Item3) chosen = entry.Item2;
        }
        if (chosen == null) {
            for (int i = 0; i < sorted.Count; i++) {
                if (!sorted[i].Item2.StartsWith("codex-auto-", StringComparison.OrdinalIgnoreCase)) {
                    sorted[i].Item1["visibility"] = "list";
                    chosen = sorted[i].Item2;
                    break;
                }
            }
        }
        if (chosen == null)
            throw new CodexSetupException(Brand.CpaOnly
                ? "CPA 服务当前没有可用的 OpenAI / Codex 模型。请检查绑定账号或服务端模型配置。"
                : "团队 GPT 分组当前没有可用模型。请联系管理员检查上游是否可用。");
        if (Brand.CpaOnly && selection != null) chosen = selection.Choose(synthesized, chosen);
        defaultModel = chosen;
        catalogJson = serializer.Serialize(new Dictionary<string, object> { { "models", synthesized } });
    }

    private void SaveCatalog(string json,string model,string version)
    {
        CheckOwnership();
        Directory.CreateDirectory(home);
        var serializer=new JavaScriptSerializer();
        bool remoteCatalog=SupportsRemoteCatalog(version);
        string metadata=Brand.CpaOnly?"\n"+CatalogMarker+CatalogSource+"\nmodel_reasoning_effort = "+serializer.Serialize(Effort):"";
        string toml=Owner+metadata+"\nmodel_provider = \"sub2-team\"\nmodel = "+serializer.Serialize(model)+
            (remoteCatalog?"":"\nmodel_catalog_json = "+serializer.Serialize(catalog))+
            "\n\n[model_providers.sub2-team]\nname = "+(Brand.CpaOnly?"\"CPAplus\"":"\"Switchbox Team\"")+"\nbase_url = "+serializer.Serialize(origin+"/v1")+
            (remoteCatalog?"\nmodel_catalog_url = "+serializer.Serialize(origin+"/v1/models"):"")+
            "\nenv_key = \"SUB2_CODEX_API_KEY\"\nwire_api = \"responses\"\nsupports_websockets = false\nrequires_openai_auth = false"+
            "\n\n[shell_environment_policy]\nexclude = [\"SUB2_CODEX_API_KEY\", \"CODEX_API_KEY\", \"OPENAI_API_KEY\", \"SWITCHBOX_MODEL_KEY\"]\n";
        if(Brand.CpaOnly && Fast)toml+=FastMarker+model+"\n";
        bool newProfile=!File.Exists(config);
        bool wroteCatalog=false;
        string previousCatalog=File.Exists(catalog)?File.ReadAllText(catalog):null;
        Changed=previousCatalog!=json;
        if(newProfile)WriteAtomically(config,toml);
        try {
            if(Changed){WriteAtomically(catalog,json);wroteCatalog=true;}
            if(!newProfile && File.ReadAllText(config)!=toml)WriteAtomically(config,toml);
        } catch {
            if(newProfile)File.Delete(config);
            else if(wroteCatalog && previousCatalog!=null)WriteAtomically(catalog,previousCatalog);
            else if(wroteCatalog && File.Exists(catalog))File.Delete(catalog);
            throw;
        }
    }

    private static Exception CatalogFailure(HttpStatusCode status,string body)
    {
        string code=null;
        if(body.Length<=8192) {
            try {
                var error=new JavaScriptSerializer().Deserialize<CatalogError>(body);
                if(error!=null)code=error.code;
            }
            catch(ArgumentException) { }
            catch(InvalidOperationException) { }
        }
        switch(code) {
        case "API_KEY_EXPIRED":
        case "API_KEY_DISABLED":
        case "INVALID_API_KEY":
            return new CodexDeviceUnavailableException();
        case "INSUFFICIENT_BALANCE":
        case "API_KEY_QUOTA_EXHAUSTED":
        case "INTERNAL_BUDGET_EXHAUSTED":
            return new CodexSetupException("团队 Codex 当前可用额度不足。请查看额度明细。");
        case "INTERNAL_KEY_BUDGET_EXHAUSTED":
            return new CodexSetupException("本设备的团队额度不足。请联系团队管理员核对设备限额。");
        case "INTERNAL_BUDGET_CONCURRENCY_LIMIT":
            return new CodexSetupException("团队请求已达并发上限。请等当前请求完成后重试。");
        case "SUBSCRIPTION_NOT_FOUND":
        case "SUBSCRIPTION_INVALID":
        case "GROUP_NOT_ALLOWED":
        case "INTERNAL_BUDGET_PERMISSION_REVOKED":
            return new CodexSetupException("当前账号没有可用的 GPT 分组权限或订阅。请联系管理员核对。");
        }
        if(status==HttpStatusCode.Unauthorized||status==HttpStatusCode.Forbidden)
            return new CodexSetupException(Brand.CpaOnly
                ?"CPA 服务拒绝了模型访问。请核对 API Key 是否有效。"
                :"团队服务拒绝了模型访问。请联系管理员核对设备密钥及 GPT 分组。");
        return new CodexSetupException((Brand.CpaOnly?"暂时无法读取 CPA 模型列表。请稍后重试（HTTP ":"暂时无法读取团队模型列表。请稍后在当前页面重试（HTTP ")+(int)status+"）。");
    }

    private void CheckOwnership()
    {
        foreach(string file in new[]{config,catalog})
            if(File.Exists(file)&&(File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidOperationException("Switchbox configuration paths must be ordinary files.");
        if(File.Exists(config)){
            using(var input=File.OpenText(config))
                if(input.ReadLine()!=Owner)throw new InvalidOperationException("The profile name is already in use.");
        } else if(File.Exists(catalog)) throw new InvalidOperationException("An unmanaged Switchbox catalog already exists.");
    }

    internal void Remove()
    {
        CheckOwnership();
        if(!File.Exists(config))return;
        File.Delete(catalog);
        File.Delete(config);
    }

    private static void WriteAtomically(string target,string contents)
    {
        string temporary=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            File.WriteAllText(temporary,contents,new UTF8Encoding(false));
            if(File.Exists(target))File.Replace(temporary,target,null);
            else File.Move(temporary,target);
        } finally {if(File.Exists(temporary))File.Delete(temporary);}
    }

    internal ProcessStartInfo LaunchStartInfo(string exe, string key)
    {
        var start = new ProcessStartInfo(exe) {
            UseShellExecute = false, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        start.EnvironmentVariables["CODEX_HOME"] = home;
        foreach (string name in new[] { "SUB2_CODEX_API_KEY", "CODEX_ACCESS_TOKEN", "CODEX_API_KEY", "OPENAI_API_KEY", "OPENAI_BASE_URL", "SWITCHBOX_MODEL_KEY" })
            start.EnvironmentVariables.Remove(name);
        return start;
    }

    internal void Launch(string exe,string key)
    {
        Process.Start(LaunchStartInfo(exe,key)).Dispose();
    }
}
