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

internal static class CodexDefaultProfile
{
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly string[] Settings = {
        "model_provider", "model", "model_catalog_json", "model_catalog_url",
        "chatgpt_base_url", "openai_base_url", "forced_login_method", "profile", "cli_auth_credentials_store"
    };

    internal static string Official(string config)
    {
        return Edit(config, new[] {
            "model_provider = \"openai\"",
            "forced_login_method = \"chatgpt\"",
            "chatgpt_base_url = \"https://chatgpt.com/backend-api/\""
        }, null);
    }

    // Match Cockpit Tools / macOS official shared-history format:
    // keep model_provider = "openai" + openai_base_url + cli_auth_credentials_store = "file" + auth.json
    // so Official Codex, CPA Codex, and Switchbox Codex share ONE canonical history without rewriting rollouts or SQLite.
    internal static string Team(string config, string model, string baseUrl, bool remoteCatalog, string catalog, string helper = null)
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
        return Edit(config, top, footer);
    }

    private static string Edit(string config, IEnumerable<string> top, IEnumerable<string> footer)
    {
        string nl = config.Contains("\r\n") ? "\r\n" : "\n";
        var result = new List<string>(top);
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
                replaceSection =
                    Regex.IsMatch(text, @"^\[\s*(?:model_providers|""model_providers""|'model_providers')\s*\.\s*(?:sub2-team|""sub2-team""|'sub2-team'|openai|""openai""|'openai')(?:\s*\]|\s*\.)") ||
                    Regex.IsMatch(text, @"^\[\s*(?:shell_environment_policy|""shell_environment_policy""|'shell_environment_policy')(?:\s*\]|\s*\.)");
            }
            if (!text.StartsWith("#")) {
                foreach (string delimiter in new[] { "\"\"\"", "'''" })
                    if (DelimiterCount(line, delimiter) % 2 != 0) { multiline = delimiter; break; }
            }
            if (replaceSection) continue;
            if ((root || !text.StartsWith("[")) && !text.StartsWith("#")) {
                var assignment = Regex.Match(text, @"^(?<key>[\w-]+|""[\w-]+""|'[\w-]+')\s*=");
                if (root && assignment.Success && Settings.Contains(assignment.Groups["key"].Value.Trim('"', '\''))) {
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

    internal static void ApplyProxyConfigAndAuth(string home, string apiKey, Func<string, string> configure, Action beforeCommit = null)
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
                backedUpOfficial = true;
            }
        }
        try {
            WriteBytesAtomically(authPath, newAuthBytes);
            WriteBytesAtomically(markerPath, Utf8.GetBytes(newAuthHash + "\n"));
            WriteBytesAtomically(configPath, Utf8.GetBytes(nextConfig));
        } catch {
            try {
                if (previousAuthBytes != null) WriteBytesAtomically(authPath, previousAuthBytes);
                else if (File.Exists(authPath)) File.Delete(authPath);
                if (previousMarker != null) WriteBytesAtomically(markerPath, Utf8.GetBytes(previousMarker + "\n"));
                else if (File.Exists(markerPath)) File.Delete(markerPath);
                if (backedUpOfficial && File.Exists(backupPath)) File.Delete(backupPath);
            } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    internal static void ApplyOfficialConfigAndAuth(string home, Action beforeCommit = null)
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

        WriteBytesAtomically(configPath, Utf8.GetBytes(nextConfig));
        if (File.Exists(backupPath)) {
            byte[] officialBytes = File.ReadAllBytes(backupPath);
            WriteBytesAtomically(authPath, officialBytes);
            File.Delete(backupPath);
            if (File.Exists(markerPath)) File.Delete(markerPath);
        } else if (File.Exists(markerPath)) {
            string marker = File.ReadAllText(markerPath, Utf8).Trim();
            if (File.Exists(authPath)) {
                string currentHash = Sha256Hex(File.ReadAllBytes(authPath));
                if (String.Equals(currentHash, marker, StringComparison.OrdinalIgnoreCase))
                    File.Delete(authPath);
            }
            File.Delete(markerPath);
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
