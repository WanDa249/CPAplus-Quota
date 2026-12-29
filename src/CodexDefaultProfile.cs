using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal enum CodexRunMode { Stopped, Team, Official }

internal sealed class OfficialAccountSlot
{
    internal string Id { get; set; }
    internal string Label { get; set; }
    internal string Email { get; set; }
    internal string Plan { get; set; }
    internal DateTime UpdatedUtc { get; set; }
    internal bool IsActive { get; set; }
}

internal static class CodexDefaultProfile
{
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly string[] Settings = {
        "model_provider", "model", "model_catalog_json", "model_catalog_url",
        "chatgpt_base_url", "openai_base_url", "forced_login_method", "profile", "cli_auth_credentials_store"
    };

    internal static string Official(string config)
    {
        if(Brand.CpaOnly && config.Contains(SpeedBackup))
            config=Edit(config,new string[0],null,speed:"restore");
        return Edit(config, new[] {
            "model_provider = \"openai\"",
            "forced_login_method = \"chatgpt\"",
            "chatgpt_base_url = \"https://chatgpt.com/backend-api/\""
        }, null);
    }

    // Match Cockpit Tools / macOS official shared-history format:
    // keep model_provider = "openai" + openai_base_url + cli_auth_credentials_store = "file" + auth.json
    // so Official Codex, CPA Codex, and Switchbox Codex share ONE canonical history without rewriting rollouts or SQLite.
    internal static string Team(string config, string model, string baseUrl, bool remoteCatalog, string catalog, string helper = null, bool fast = false)
    {
        var json = new JavaScriptSerializer();
        var top = new List<string> {
            "model_provider = \"openai\"",
            "model = " + json.Serialize(model)
        };
        if (!remoteCatalog && !String.IsNullOrEmpty(catalog))
            top.Add("model_catalog_json = " + json.Serialize(catalog));
        top.Add("openai_base_url = " + json.Serialize(baseUrl));
        top.Add("cli_auth_credentials_store = \"file\"");
        var footer = new List<string> {
            "[shell_environment_policy]",
            "exclude = [\"SUB2_CODEX_API_KEY\", \"CODEX_API_KEY\", \"OPENAI_API_KEY\", \"SWITCHBOX_MODEL_KEY\"]"
        };
        return Edit(Brand.CpaOnly ? WithSpeed(config,fast) : config, top, footer);
    }

    internal static string RootSetting(string config, string key)
    {
        foreach (string line in Regex.Split(config,"\r\n|\n")) {
            string text=line.TrimStart();
            if(text.StartsWith("["))break;
            if(text.StartsWith("#"))continue;
            if(text.Contains("\"\"\"") || text.Contains("\x27\x27\x27"))break;
            int equals=text.IndexOf('=');
            if(equals<0 || text.Substring(0,equals).Trim().Trim('"','\'')!=key)continue;
            string value=text.Substring(equals+1).Trim();
            string raw=UnquoteTomlValue(value);
            return value.StartsWith("\"")?raw.Replace("\\\\","\\"):raw;
        }
        return null;
    }

    internal static string WithSelection(string config,string model,string effort)
    {
        if (!Brand.CpaOnly || effort==null) return config;
        var json=new JavaScriptSerializer();
        return Edit(config,new[]{"model = "+json.Serialize(model),"model_reasoning_effort = "+json.Serialize(effort)},null,true);
    }

    // Store only the original root assignment alongside the managed override.
    // Keeping both in one file makes the existing atomic switch/rollback cover both.
    private const string SpeedBackup="# CPA original service_tier: ";
    internal static string WithSpeed(string config,bool fast)
    {
        return Edit(config,new string[0],null,speed:fast?"priority":"default");
    }

    private static string Edit(string config, IEnumerable<string> top, IEnumerable<string> footer,bool selectionOnly=false,string speed=null)
    {
        string nl = config.Contains("\r\n") ? "\r\n" : "\n";
        var result = new List<string>(top);
        string original=null,currentTier=null;
        bool root = true, replaceSection = false;
        string multiline = null;
        foreach (string line in Regex.Split(config, "\r\n|\n")) {
            string text = line.TrimStart();
            if (multiline != null) {
                if (!replaceSection) result.Add(line);
                if (DelimiterCount(line, multiline) % 2 != 0) multiline = null;
                continue;
            }
            if (text.StartsWith("[")) {
                root = false;
                replaceSection = speed==null && !selectionOnly && (
                    Regex.IsMatch(text, @"^\[\s*(?:model_providers|""model_providers""|'model_providers')\s*\.\s*(?:sub2-team|""sub2-team""|'sub2-team'|openai|""openai""|'openai')(?:\s*\]|\s*\.)") ||
                    Regex.IsMatch(text, @"^\[\s*(?:shell_environment_policy|""shell_environment_policy""|'shell_environment_policy')(?:\s*\]|\s*\.)"));
            }
            if (!text.StartsWith("#")) {
                foreach (string delimiter in new[] { "\"\"\"", "'''" })
                    if (DelimiterCount(line, delimiter) % 2 != 0) { multiline = delimiter; break; }
            }
            if (replaceSection) continue;
            if(speed!=null) {
                if(root && line.StartsWith(SpeedBackup,StringComparison.Ordinal)) {
                    if(original!=null)throw new CodexSetupException("存在重复的速度备份，请检查配置。");
                    original=line.Substring(SpeedBackup.Length);
                } else if(root && Regex.IsMatch(text,@"^(?:service_tier|""service_tier""|'service_tier')\s*=")) {
                    if(currentTier!=null || multiline!=null)throw new CodexSetupException("无法安全修改速度配置。");
                    currentTier=line;
                } else result.Add(line);
                continue;
            }
            if ((root || !text.StartsWith("[")) && !text.StartsWith("#")) {
                var assignment = Regex.Match(text, @"^(?<key>[\w-]+|""[\w-]+""|'[\w-]+')\s*=");
                string key=assignment.Groups["key"].Value.Trim('"', '\'');
                if (root && assignment.Success && (selectionOnly ? key=="model" || key=="model_reasoning_effort" : Settings.Contains(key))) {
                    if (multiline != null) throw new CodexSetupException("当前 Codex 路由使用多行配置，无法安全自动切换。");
                    continue;
                }
                if (root && Regex.IsMatch(text, @"^model_providers\s*="))
                    throw new CodexSetupException("当前 Codex 使用内联供应商配置，无法安全自动切换。");
                if (root && Regex.IsMatch(text, @"^model_providers\s*\.\s*(?:sub2-team|""sub2-team""|'sub2-team'|openai|""openai""|'openai')\s*\."))
                    throw new CodexSetupException("当前 Codex 使用点号定义供应商，无法安全自动切换。");
            }
            result.Add(line);
        }
        if (multiline != null) throw new CodexSetupException("Codex 配置存在未闭合的多行字符串。");
        if(speed!=null) {
            if(speed=="restore" && original==null)return config;
            string saved=original??currentTier??"-";
            if(saved!="-" && !Regex.IsMatch(saved,@"^\s*(?:service_tier|""service_tier""|'service_tier')\s*=\s*(?:""[\w.-]+""|'[\w.-]+')\s*(?:#.*)?$"))
                throw new CodexSetupException("速度配置格式异常，未修改。");
            if(speed=="restore") {
                if(saved!="-")result.Insert(0,saved);
            } else {
                result.Insert(0,SpeedBackup+saved);
                result.Insert(0,"service_tier = \""+speed+"\"");
            }
        }
        if (footer != null) {
            if (result.Count > 0 && !String.IsNullOrWhiteSpace(result[result.Count - 1])) result.Add("");
            result.AddRange(footer);
        }
        return String.Join(nl, result).TrimEnd('\r', '\n') + nl;
    }

    private static int DelimiterCount(string line, string delimiter)
    {
        return Regex.Matches(line, "(?<!\\\\)" + Regex.Escape(delimiter)).Count;
    }

    internal static string RenderAuthJson(string apiKey)
    {
        var json = new JavaScriptSerializer();
        return "{\n  \"OPENAI_API_KEY\": " + json.Serialize(apiKey) + ",\n  \"auth_mode\": \"apikey\"\n}\n";
    }

    private static string Sha256Hex(byte[] bytes)
    {
        using (var sha = SHA256.Create()) {
            byte[] hash = sha.ComputeHash(bytes);
            var sb = new StringBuilder(hash.Length * 2);
            foreach (byte b in hash) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }

    private static void RequireLocalPath(string path)
    {
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new CodexSetupException("Codex 配置文件不能是符号链接。");
        if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new CodexSetupException("Codex 配置目录不能是符号链接。");
    }

    private static void WriteBytesAtomically(string target, byte[] bytes)
    {
        string tmp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllBytes(tmp, bytes);
            if (File.Exists(target)) File.Replace(tmp, target, null);
            else File.Move(tmp, target);
        } finally {
            if (File.Exists(tmp)) try { File.Delete(tmp); } catch (IOException) { }
        }
    }

    private static void NormalizeLegacyHistoryIfNeeded(string home)
    {
        string work = Path.Combine(home, "switchbox-history");
        if (File.Exists(Path.Combine(work, "team-active")) || Directory.Exists(Path.Combine(work, "pending"))) {
            CodexHistorySwitch.SwitchProfileCancelable(home, false, true, null, CancellationToken.None, null);
        }
    }

    internal static string OfficialAccountsDirectory(string home)
    {
        return Path.Combine(Path.GetFullPath(home), "official-accounts");
    }

    private static bool IsValidSlotId(string slotId)
    {
        return !String.IsNullOrEmpty(slotId) && Regex.IsMatch(slotId, "^[0-9a-f]{16}$");
    }

    private static Dictionary<string, object> DecodeJwtPayload(string jwt)
    {
        if (String.IsNullOrWhiteSpace(jwt)) return null;
        string[] parts = jwt.Trim().Split('.');
        if (parts.Length < 2) return null;
        string payload = parts[1].Replace('-', '+').Replace('_', '/');
        int pad = payload.Length % 4;
        if (pad == 2) payload += "==";
        else if (pad == 3) payload += "=";
        else if (pad != 0) return null;
        try {
            byte[] raw = Convert.FromBase64String(payload);
            string text = Encoding.UTF8.GetString(raw);
            return new JavaScriptSerializer().DeserializeObject(text) as Dictionary<string, object>;
        } catch (FormatException) { return null; }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private static string DictString(Dictionary<string, object> dict, string key)
    {
        object value;
        if (dict == null || !dict.TryGetValue(key, out value) || value == null) return null;
        string s = value as string;
        return String.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    private static byte[] StripUtf8Bom(byte[] bytes)
    {
        if (bytes != null && bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) {
            byte[] stripped = new byte[bytes.Length - 3];
            Buffer.BlockCopy(bytes, 3, stripped, 0, stripped.Length);
            return stripped;
        }
        return bytes;
    }

    internal static bool TryParseOfficialAuth(byte[] bytes, out string slotId, out string label, out string email, out string plan)
    {
        slotId = null; label = null; email = null; plan = null;
        bytes = StripUtf8Bom(bytes);
        if (bytes == null || bytes.Length == 0 || bytes.Length > 1024 * 1024) return false;
        Dictionary<string, object> root;
        try {
            string text = Encoding.UTF8.GetString(bytes);
            root = new JavaScriptSerializer().DeserializeObject(text) as Dictionary<string, object>;
        } catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        if (root == null) return false;

        string authMode = DictString(root, "auth_mode");
        if (String.Equals(authMode, "apikey", StringComparison.OrdinalIgnoreCase)) return false;

        object tokensObj;
        Dictionary<string, object> tokens = root.TryGetValue("tokens", out tokensObj) ? tokensObj as Dictionary<string, object> : null;
        string idToken = DictString(tokens, "id_token") ?? DictString(root, "id_token");
        string accessToken = DictString(tokens, "access_token") ?? DictString(root, "access_token");
        string refreshToken = DictString(tokens, "refresh_token") ?? DictString(root, "refresh_token");
        string accountId = DictString(tokens, "account_id") ?? DictString(root, "account_id");
        if (String.IsNullOrEmpty(idToken) && String.IsNullOrEmpty(accessToken) && String.IsNullOrEmpty(refreshToken))
            return false;

        foreach (string jwt in new[] { idToken, accessToken }) {
            var claims = DecodeJwtPayload(jwt);
            if (claims == null) continue;
            if (email == null) email = DictString(claims, "email");
            object authClaimsObj;
            var authClaims = claims.TryGetValue("https://api.openai.com/auth", out authClaimsObj)
                ? authClaimsObj as Dictionary<string, object> : null;
            if (authClaims != null) {
                if (accountId == null) accountId = DictString(authClaims, "chatgpt_account_id");
                if (plan == null) plan = DictString(authClaims, "chatgpt_plan_type");
            }
            object profileObj;
            var profile = claims.TryGetValue("https://api.openai.com/profile", out profileObj)
                ? profileObj as Dictionary<string, object> : null;
            if (email == null && profile != null) email = DictString(profile, "email");
        }

        string identityKey;
        if (!String.IsNullOrEmpty(email) || !String.IsNullOrEmpty(accountId)) {
            identityKey = (email ?? "").ToLowerInvariant() + "|" + (accountId ?? "").ToLowerInvariant();
        } else if (!String.IsNullOrEmpty(refreshToken)) {
            identityKey = "rt|" + refreshToken;
        } else {
            identityKey = "raw|" + Sha256Hex(bytes);
        }
        slotId = Sha256Hex(Utf8.GetBytes(identityKey)).Substring(0, 16);

        string planTag = null;
        if (!String.IsNullOrEmpty(plan)) {
            string p = plan.Trim().ToLowerInvariant();
            if (p == "plus") planTag = "Plus";
            else if (p == "pro") planTag = "Pro";
            else if (p == "team") planTag = "Team";
            else if (p == "enterprise") planTag = "Enterprise";
            else if (p == "free") planTag = "Free";
            else planTag = plan.Trim();
        }
        if (!String.IsNullOrEmpty(email)) {
            label = String.IsNullOrEmpty(planTag) ? email : (email + " (" + planTag + ")");
        } else if (!String.IsNullOrEmpty(accountId)) {
            string shortId = accountId.Length > 8 ? accountId.Substring(0, 8) : accountId;
            label = String.IsNullOrEmpty(planTag) ? ("官方账号 · " + shortId) : ("官方账号 · " + shortId + " (" + planTag + ")");
        } else {
            label = "官方账号 · " + slotId.Substring(0, 6);
        }
        return true;
    }

    private static string SaveOfficialAuthSnapshot(string home, byte[] bytes, bool markActive)
    {
        bytes = StripUtf8Bom(bytes);
        string slotId, label, email, plan;
        if (!TryParseOfficialAuth(bytes, out slotId, out label, out email, out plan)) return null;
        string dir = OfficialAccountsDirectory(home);
        Directory.CreateDirectory(dir);
        RequireLocalPath(dir);
        string slotPath = Path.Combine(dir, slotId + ".auth.json");
        RequireLocalPath(slotPath);
        WriteBytesAtomically(slotPath, bytes);
        if (markActive) {
            string activePath = Path.Combine(dir, ".active");
            RequireLocalPath(activePath);
            WriteBytesAtomically(activePath, Utf8.GetBytes(slotId + "\n"));
        }
        return slotId;
    }

    private static string ReadActiveOfficialSlotId(string home)
    {
        try {
            string activePath = Path.Combine(OfficialAccountsDirectory(home), ".active");
            if (!File.Exists(activePath)) return null;
            RequireLocalPath(activePath);
            string id = File.ReadAllText(activePath, Utf8).Trim().ToLowerInvariant();
            return IsValidSlotId(id) ? id : null;
        } catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (CodexSetupException) { return null; }
    }

    internal static void SyncOfficialAccounts(string home)
    {
        if (String.IsNullOrWhiteSpace(home)) return;
        home = Path.GetFullPath(home);
        if (!Directory.Exists(home)) return;
        try {
            RequireLocalPath(home);
            string backupPath = Path.Combine(home, "auth.official.backup.json");
            if (File.Exists(backupPath)) {
                RequireLocalPath(backupPath);
                SaveOfficialAuthSnapshot(home, File.ReadAllBytes(backupPath), false);
            }
            string authPath = Path.Combine(home, "auth.json");
            string markerPath = Path.Combine(home, ".proxy-auth.sha256");
            if (File.Exists(authPath)) {
                RequireLocalPath(authPath);
                byte[] currentBytes = File.ReadAllBytes(authPath);
                string marker = File.Exists(markerPath) ? File.ReadAllText(markerPath, Utf8).Trim() : null;
                bool isProxy = !String.IsNullOrEmpty(marker) &&
                    String.Equals(Sha256Hex(currentBytes), marker, StringComparison.OrdinalIgnoreCase);
                if (!isProxy) {
                    SaveOfficialAuthSnapshot(home, currentBytes, true);
                }
            }
        } catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (CodexSetupException) { }
    }

    internal static List<OfficialAccountSlot> ListOfficialAccounts(string home)
    {
        var result = new List<OfficialAccountSlot>();
        if (String.IsNullOrWhiteSpace(home)) return result;
        SyncOfficialAccounts(home);
        string dir = OfficialAccountsDirectory(home);
        if (!Directory.Exists(dir)) return result;
        string activeId = ReadActiveOfficialSlotId(home);
        try {
            RequireLocalPath(dir);
            foreach (string file in Directory.GetFiles(dir, "*.auth.json")) {
                try {
                    RequireLocalPath(file);
                    byte[] bytes = File.ReadAllBytes(file);
                    string slotId, label, email, plan;
                    if (!TryParseOfficialAuth(bytes, out slotId, out label, out email, out plan)) continue;
                    string expectedName = slotId + ".auth.json";
                    if (!String.Equals(Path.GetFileName(file), expectedName, StringComparison.OrdinalIgnoreCase)) continue;
                    result.Add(new OfficialAccountSlot {
                        Id = slotId,
                        Label = label,
                        Email = email,
                        Plan = plan,
                        UpdatedUtc = File.GetLastWriteTimeUtc(file),
                        IsActive = String.Equals(slotId, activeId, StringComparison.OrdinalIgnoreCase)
                    });
                } catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (CodexSetupException) { }
            }
        } catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (CodexSetupException) { }
        result.Sort((a, b) => {
            if (a.IsActive != b.IsActive) return a.IsActive ? -1 : 1;
            int cmp = b.UpdatedUtc.CompareTo(a.UpdatedUtc);
            return cmp != 0 ? cmp : String.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase);
        });
        return result;
    }

    internal static bool RemoveOfficialAccount(string home, string slotId)
    {
        if (String.IsNullOrWhiteSpace(home) || !IsValidSlotId(slotId)) return false;
        string dir = OfficialAccountsDirectory(home);
        string path = Path.Combine(dir, slotId + ".auth.json");
        RequireLocalPath(dir);
        RequireLocalPath(path);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        string activePath = Path.Combine(dir, ".active");
        if (File.Exists(activePath) && String.Equals(ReadActiveOfficialSlotId(home), slotId, StringComparison.OrdinalIgnoreCase)) {
            try { File.Delete(activePath); } catch (IOException) { }
        }
        return true;
    }

    internal static void ApplyProxyConfigAndAuth(string home, string apiKey, Func<string, string> configure, Action beforeCommit = null, Action saveCatalog = null)
    {
        home = Path.GetFullPath(home);
        Directory.CreateDirectory(home);
        RequireLocalPath(home);
        NormalizeLegacyHistoryIfNeeded(home);
        string configPath = Path.Combine(home, "config.toml");
        string authPath = Path.Combine(home, "auth.json");
        string backupPath = Path.Combine(home, "auth.official.backup.json");
        string markerPath = Path.Combine(home, ".proxy-auth.sha256");
        foreach (string p in new[] { configPath, authPath, backupPath, markerPath }) RequireLocalPath(p);

        string previousConfig = File.Exists(configPath) ? File.ReadAllText(configPath, Utf8) : "";
        bool hadConfig=File.Exists(configPath);
        string nextConfig = configure(previousConfig);
        byte[] newAuthBytes = Utf8.GetBytes(RenderAuthJson(apiKey));
        string newAuthHash = Sha256Hex(newAuthBytes);

        if (beforeCommit != null) beforeCommit();

        byte[] previousAuthBytes = File.Exists(authPath) ? File.ReadAllBytes(authPath) : null;
        string previousMarker = File.Exists(markerPath) ? File.ReadAllText(markerPath, Utf8).Trim() : null;
        bool backedUpOfficial = false;
        if (previousAuthBytes != null) {
            string existingHash = Sha256Hex(previousAuthBytes);
            bool alreadyProxy = !String.IsNullOrEmpty(previousMarker) &&
                String.Equals(existingHash, previousMarker, StringComparison.OrdinalIgnoreCase);
            if (!alreadyProxy) {
                WriteBytesAtomically(backupPath, previousAuthBytes);
                SaveOfficialAuthSnapshot(home, previousAuthBytes, true);
                backedUpOfficial = true;
            }
        }
        try {
            WriteBytesAtomically(authPath, newAuthBytes);
            WriteBytesAtomically(markerPath, Utf8.GetBytes(newAuthHash + "\n"));
            WriteBytesAtomically(configPath, Utf8.GetBytes(nextConfig));
            if(saveCatalog!=null)saveCatalog();
        } catch {
            try {
                if (previousAuthBytes != null) WriteBytesAtomically(authPath, previousAuthBytes);
                else if (File.Exists(authPath)) File.Delete(authPath);
                if (previousMarker != null) WriteBytesAtomically(markerPath, Utf8.GetBytes(previousMarker + "\n"));
                else if (File.Exists(markerPath)) File.Delete(markerPath);
                if (backedUpOfficial && File.Exists(backupPath)) File.Delete(backupPath);
                if (saveCatalog!=null && File.Exists(configPath) && File.ReadAllText(configPath,Utf8)==nextConfig) {
                    if (hadConfig) WriteBytesAtomically(configPath,Utf8.GetBytes(previousConfig));
                    else File.Delete(configPath);
                }
            } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    internal static void ApplyOfficialConfigAndAuth(string home, Action beforeCommit = null, string targetSlotId = null, bool prepareNewLogin = false)
    {
        home = Path.GetFullPath(home);
        Directory.CreateDirectory(home);
        RequireLocalPath(home);
        NormalizeLegacyHistoryIfNeeded(home);
        string configPath = Path.Combine(home, "config.toml");
        string authPath = Path.Combine(home, "auth.json");
        string backupPath = Path.Combine(home, "auth.official.backup.json");
        string markerPath = Path.Combine(home, ".proxy-auth.sha256");
        foreach (string p in new[] { configPath, authPath, backupPath, markerPath }) RequireLocalPath(p);

        string previousConfig = File.Exists(configPath) ? File.ReadAllText(configPath, Utf8) : "";
        string nextConfig = Official(previousConfig);

        if (beforeCommit != null) beforeCommit();

        // Always capture current official auth into official-accounts pool before modifying auth.json.
        SyncOfficialAccounts(home);

        WriteBytesAtomically(configPath, Utf8.GetBytes(nextConfig));

        if (prepareNewLogin) {
            if (File.Exists(authPath)) File.Delete(authPath);
            if (File.Exists(backupPath)) File.Delete(backupPath);
            if (File.Exists(markerPath)) File.Delete(markerPath);
            return;
        }

        if (IsValidSlotId(targetSlotId)) {
            string dir = OfficialAccountsDirectory(home);
            string slotPath = Path.Combine(dir, targetSlotId + ".auth.json");
            RequireLocalPath(dir);
            RequireLocalPath(slotPath);
            if (!File.Exists(slotPath))
                throw new CodexSetupException("所选官方账号的本地登录态已不存在，请重新登录。");
            byte[] slotBytes = File.ReadAllBytes(slotPath);
            WriteBytesAtomically(authPath, slotBytes);
            WriteBytesAtomically(Path.Combine(dir, ".active"), Utf8.GetBytes(targetSlotId + "\n"));
            if (File.Exists(backupPath)) File.Delete(backupPath);
            if (File.Exists(markerPath)) File.Delete(markerPath);
            return;
        }

        if (File.Exists(backupPath)) {
            byte[] officialBytes = StripUtf8Bom(File.ReadAllBytes(backupPath));
            WriteBytesAtomically(authPath, officialBytes);
            SaveOfficialAuthSnapshot(home, officialBytes, true);
            File.Delete(backupPath);
            if (File.Exists(markerPath)) File.Delete(markerPath);
        } else if (File.Exists(markerPath)) {
            string marker = File.ReadAllText(markerPath, Utf8).Trim();
            bool removedProxy = false;
            if (File.Exists(authPath)) {
                string currentHash = Sha256Hex(File.ReadAllBytes(authPath));
                if (String.Equals(currentHash, marker, StringComparison.OrdinalIgnoreCase)) {
                    File.Delete(authPath);
                    removedProxy = true;
                }
            }
            File.Delete(markerPath);
            if (removedProxy || !File.Exists(authPath)) {
                string activeId = ReadActiveOfficialSlotId(home);
                if (IsValidSlotId(activeId)) {
                    string slotPath = Path.Combine(OfficialAccountsDirectory(home), activeId + ".auth.json");
                    if (File.Exists(slotPath)) {
                        RequireLocalPath(slotPath);
                        WriteBytesAtomically(authPath, File.ReadAllBytes(slotPath));
                    }
                }
            }
        }
    }

    internal static string CredentialTarget(string origin) { return CodexConnection.Credential(origin) + "/Provider"; }

    internal static string CredentialHelperPath()
    {
        string directory = Path.Combine(Brand.LocalData, "Codex");
        string prefix = Brand.CpaOnly ? "CPAplusCredential-" : "SwitchboxCredential-";
        return Path.Combine(directory, prefix + typeof(Program).Assembly.GetName().Version + ".exe");
    }
    internal static string InstallCredentialHelper()
    {
        string target = CredentialHelperPath();
        string directory = Path.GetDirectoryName(target);
        Directory.CreateDirectory(directory);
        if (!File.Exists(target)) {
            string temporary = target + "." + Guid.NewGuid().ToString("N");
            try { File.Copy(Application.ExecutablePath, temporary); File.Move(temporary, target); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        try {
            string pattern = Brand.CpaOnly ? "CPAplusCredential-*.exe" : "SwitchboxCredential-*.exe";
            foreach (string stale in Directory.GetFiles(directory, pattern)) {
                if (String.Equals(stale, target, StringComparison.OrdinalIgnoreCase)) continue;
                try { File.Delete(stale); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return target;
    }

    private static string UnquoteTomlValue(string raw)
    {
        string value = raw.Trim();
        if (value.StartsWith("\"") || value.StartsWith("'")) {
            char q = value[0];
            int end = value.IndexOf(q, 1);
            if (end > 0) return value.Substring(1, end - 1);
        }
        int hash = value.IndexOf('#');
        if (hash >= 0) value = value.Substring(0, hash);
        return value.Trim();
    }

    internal static CodexRunMode DetectRunMode(bool codexRunning, string configToml)
    {
        if (!codexRunning) return CodexRunMode.Stopped;
        if (String.IsNullOrEmpty(configToml)) return CodexRunMode.Official;
        bool hasCustomBaseUrl = false;
        foreach (string rawLine in Regex.Split(configToml, "\r\n|\n")) {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            if (line.StartsWith("[")) break;
            var providerMatch = Regex.Match(line, @"^(?:model_provider|""model_provider""|'model_provider')\s*=\s*(.+)$");
            if (providerMatch.Success) {
                string provider = UnquoteTomlValue(providerMatch.Groups[1].Value);
                if (String.Equals(provider, "sub2-team", StringComparison.OrdinalIgnoreCase))
                    return CodexRunMode.Team;
                continue;
            }
            var baseMatch = Regex.Match(line, @"^(?:openai_base_url|""openai_base_url""|'openai_base_url')\s*=\s*(.+)$");
            if (baseMatch.Success) {
                string url = UnquoteTomlValue(baseMatch.Groups[1].Value).TrimEnd('/');
                if (!String.IsNullOrEmpty(url) &&
                    !String.Equals(url, "https://api.openai.com/v1", StringComparison.OrdinalIgnoreCase) &&
                    !String.Equals(url, "https://api.openai.com", StringComparison.OrdinalIgnoreCase))
                    hasCustomBaseUrl = true;
            }
        }
        return hasCustomBaseUrl ? CodexRunMode.Team : CodexRunMode.Official;
    }

    internal static CodexRunMode ReadCurrentMode(bool codexRunning, string home)
    {
        if (!codexRunning) return CodexRunMode.Stopped;
        try {
            if (String.IsNullOrEmpty(home)) return CodexRunMode.Official;
            string path = Path.Combine(home, "config.toml");
            if (!File.Exists(path)) return CodexRunMode.Official;
            return DetectRunMode(true, File.ReadAllText(path));
        } catch (IOException) { return CodexRunMode.Official; }
        catch (UnauthorizedAccessException) { return CodexRunMode.Official; }
        catch (SystemException) { return CodexRunMode.Official; }
    }
}
