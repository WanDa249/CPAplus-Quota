using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class CpaPublicRelease
{
    internal string Version { get; set; }
    internal string AssetName { get; set; }
    internal string DownloadUrl { get; set; }
    internal string ChecksumsUrl { get; set; }
}

internal static class CpaPublicUpdater
{
    internal const string ReleasesApiUrl = "https://api.github.com/repos/WanDa249/CPAplus-Quota/releases?per_page=20";
    internal const string ReleasesAtomUrl = "https://github.com/WanDa249/CPAplus-Quota/releases.atom";
    internal const string ReleasesWebUrl = "https://github.com/WanDa249/CPAplus-Quota/releases";
    private const string TagPrefix = "cpa-windows-v";

    internal static bool IsNewerVersion(string candidate, string current)
    {
        if (Sub2QuotaApi.IsNewerVersion(candidate, current)) return true;
        if (String.IsNullOrWhiteSpace(candidate) || String.IsNullOrWhiteSpace(current)) return false;
        string c = candidate.Trim();
        string cur = current.Trim();
        if (c.StartsWith("v", StringComparison.OrdinalIgnoreCase)) c = c.Substring(1);
        if (cur.StartsWith("v", StringComparison.OrdinalIgnoreCase)) cur = cur.Substring(1);
        int cDash = c.IndexOf('-');
        int curDash = cur.IndexOf('-');
        string cCore = cDash >= 0 ? c.Substring(0, cDash) : c;
        string curCore = curDash >= 0 ? cur.Substring(0, curDash) : cur;
        if (!String.Equals(cCore, curCore, StringComparison.Ordinal)) return false;
        // Stable release (no suffix) is newer than prerelease of same core version.
        if (cDash < 0 && curDash >= 0) return true;
        if (cDash >= 0 && curDash < 0) return false;
        if (cDash >= 0 && curDash >= 0)
            return String.CompareOrdinal(c.Substring(cDash + 1), cur.Substring(curDash + 1)) > 0;
        return false;
    }

    internal static bool IsAllowedDownloadUri(Uri uri)
    {
        if (uri == null || !uri.IsAbsoluteUri) return false;
        if (!String.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (!String.IsNullOrEmpty(uri.UserInfo)) return false;
        string host = (uri.Host ?? "").ToLowerInvariant();
        return host == "github.com" || host == "api.github.com" ||
               host == "objects.githubusercontent.com" ||
               host.EndsWith(".githubusercontent.com", StringComparison.Ordinal);
    }

    internal static CpaPublicRelease ParseLatestWindowsRelease(string releasesJson)
    {
        if (String.IsNullOrWhiteSpace(releasesJson)) return null;
        object parsed;
        try { parsed = new JavaScriptSerializer().DeserializeObject(releasesJson); }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }

        var list = parsed as object[];
        if (list == null) return null;
        CpaPublicRelease best = null;
        foreach (object itemObj in list) {
            var item = itemObj as Dictionary<string, object>;
            if (item == null) continue;
            object draftObj;
            if (item.TryGetValue("draft", out draftObj) && draftObj is bool && (bool)draftObj) continue;
            object tagObj;
            string tag = item.TryGetValue("tag_name", out tagObj) ? (tagObj as string) : null;
            if (String.IsNullOrWhiteSpace(tag) || !tag.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            string version = tag.Substring(TagPrefix.Length).Trim();
            if (version.Length == 0) continue;

            object assetsObj;
            var assets = item.TryGetValue("assets", out assetsObj) ? (assetsObj as object[]) : null;
            if (assets == null) continue;

            string expectedAsset = "CPAplusQuota-" + version + ".exe";
            string downloadUrl = null;
            string fallbackAssetName = null;
            string fallbackDownloadUrl = null;
            string checksumsUrl = null;
            foreach (object assetObj in assets) {
                var asset = assetObj as Dictionary<string, object>;
                if (asset == null) continue;
                object nameObj, urlObj;
                string name = asset.TryGetValue("name", out nameObj) ? (nameObj as string) : null;
                string url = asset.TryGetValue("browser_download_url", out urlObj) ? (urlObj as string) : null;
                if (String.IsNullOrEmpty(name) || String.IsNullOrEmpty(url)) continue;
                Uri uri;
                if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || !IsAllowedDownloadUri(uri)) continue;
                if (String.Equals(name, expectedAsset, StringComparison.OrdinalIgnoreCase)) downloadUrl = url;
                else if (fallbackDownloadUrl == null && name.StartsWith("CPAplusQuota", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) {
                    fallbackAssetName = name;
                    fallbackDownloadUrl = url;
                }
                else if (String.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) checksumsUrl = url;
            }
            string chosenUrl = downloadUrl ?? fallbackDownloadUrl;
            string chosenName = downloadUrl != null ? expectedAsset : fallbackAssetName;
            if (chosenUrl == null) continue;
            if (best == null || IsNewerVersion(version, best.Version)) {
                best = new CpaPublicRelease {
                    Version = version,
                    AssetName = chosenName,
                    DownloadUrl = chosenUrl,
                    ChecksumsUrl = checksumsUrl
                };
            }
        }
        return best;
    }

    internal static CpaPublicRelease ParseLatestWindowsReleaseFromAtom(string atomXml)
    {
        if (String.IsNullOrWhiteSpace(atomXml)) return null;
        CpaPublicRelease best = null;
        foreach (Match match in Regex.Matches(atomXml, @"releases/tag/(cpa-windows-v([0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.]+)?))", RegexOptions.IgnoreCase)) {
            string tag = match.Groups[1].Value;
            string version = match.Groups[2].Value;
            string assetName = "CPAplusQuota-" + version + ".exe";
            if (best == null || IsNewerVersion(version, best.Version)) {
                best = new CpaPublicRelease {
                    Version = version,
                    AssetName = assetName,
                    DownloadUrl = "https://github.com/WanDa249/CPAplus-Quota/releases/download/" + tag + "/" + assetName,
                    ChecksumsUrl = "https://github.com/WanDa249/CPAplus-Quota/releases/download/" + tag + "/SHA256SUMS.txt"
                };
            }
        }
        return best;
    }

    internal static string ParseSha256ForFile(string checksumsText, string filename)
    {
        if (String.IsNullOrWhiteSpace(checksumsText) || String.IsNullOrWhiteSpace(filename)) return null;
        foreach (string line in Regex.Split(checksumsText, "\r\n|\n")) {
            var match = Regex.Match(line.Trim(), @"^([0-9a-fA-F]{64})\s+\*?(.+)$");
            if (!match.Success) continue;
            string listed = match.Groups[2].Value.Trim();
            if (String.Equals(listed, filename, StringComparison.OrdinalIgnoreCase) ||
                String.Equals(Path.GetFileName(listed), filename, StringComparison.OrdinalIgnoreCase))
                return match.Groups[1].Value.ToLowerInvariant();
        }
        return null;
    }

    private static HttpRequestMessage CreatePublicRequest(Uri uri, bool acceptJson)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, uri);
        req.Headers.TryAddWithoutValidation("User-Agent", "CPAplusQuota/" + UiFonts.AppVersion);
        if (acceptJson) req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        req.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        return req;
    }

    private static async Task<HttpResponseMessage> SendWithAllowedRedirectsAsync(HttpClient client, Uri initialUri, bool acceptJson, CancellationToken cancellation)
    {
        Uri current = initialUri;
        for (int hop = 0; hop < 6; hop++) {
            if (!IsAllowedDownloadUri(current))
                throw new InvalidOperationException("更新地址不在受信任的 GitHub 域名白名单内，已取消下载。");
            using (var req = CreatePublicRequest(current, acceptJson)) {
                var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellation);
                int code = (int)response.StatusCode;
                if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308) {
                    var loc = response.Headers.Location;
                    response.Dispose();
                    if (loc == null) throw new HttpRequestException("更新跳转缺少目标地址。");
                    current = loc.IsAbsoluteUri ? loc : new Uri(current, loc);
                    continue;
                }
                return response;
            }
        }
        throw new HttpRequestException("更新跳转次数过多。");
    }

    internal static async Task<CpaPublicRelease> FetchLatestWindowsReleaseAsync(CancellationToken cancellation)
    {
        Exception primaryError = null;
        using (var handler = ServiceEndpoint.CreateHttpHandler())
        using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) }) {
            try {
                using (var response = await SendWithAllowedRedirectsAsync(client, new Uri(ReleasesApiUrl), true, cancellation)) {
                    if (response.IsSuccessStatusCode) {
                        string body = await response.Content.ReadAsStringAsync();
                        var parsed = ParseLatestWindowsRelease(body);
                        if (parsed != null) return parsed;
                    }
                }
            } catch (HttpRequestException ex) { primaryError = ex; }
            catch (IOException ex) { primaryError = ex; }
            catch (InvalidOperationException ex) { primaryError = ex; }

            // Fallback to GitHub public Releases Atom feed (no 60/hr API rate limit).
            using (var atomResp = await SendWithAllowedRedirectsAsync(client, new Uri(ReleasesAtomUrl), false, cancellation)) {
                if (!atomResp.IsSuccessStatusCode) {
                    if (primaryError != null) throw primaryError;
                    atomResp.EnsureSuccessStatusCode();
                }
                string atom = await atomResp.Content.ReadAsStringAsync();
                return ParseLatestWindowsReleaseFromAtom(atom);
            }
        }
    }

    internal static async Task DownloadReleaseAsync(CpaPublicRelease release, string destinationPath, Action<int> onProgress, CancellationToken cancellation)
    {
        if (release == null || String.IsNullOrWhiteSpace(release.DownloadUrl))
            throw new InvalidOperationException("未找到可用的公开更新包。");
        string expectedSha256 = null;
        if (!String.IsNullOrWhiteSpace(release.ChecksumsUrl)) {
            using (var handler = ServiceEndpoint.CreateHttpHandler())
            using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) })
            using (var resp = await SendWithAllowedRedirectsAsync(client, new Uri(release.ChecksumsUrl), false, cancellation)) {
                if (resp.IsSuccessStatusCode) {
                    string sums = await resp.Content.ReadAsStringAsync();
                    expectedSha256 = ParseSha256ForFile(sums, release.AssetName);
                }
            }
        }

        using (var handler = ServiceEndpoint.CreateHttpHandler())
        using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) })
        using (var response = await SendWithAllowedRedirectsAsync(client, new Uri(release.DownloadUrl), false, cancellation)) {
            response.EnsureSuccessStatusCode();
            long? totalBytes = response.Content.Headers.ContentLength;
            long copied = 0;
            int lastPercent = -1;
            using (var sha = SHA256.Create())
            using (var source = await response.Content.ReadAsStreamAsync())
            using (var target = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true)) {
                byte[] buffer = new byte[65536];
                int read;
                while ((read = await source.ReadAsync(buffer, 0, buffer.Length, cancellation)) > 0) {
                    sha.TransformBlock(buffer, 0, read, null, 0);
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
                sha.TransformFinalBlock(new byte[0], 0, 0);
                await target.FlushAsync(cancellation);
                if (totalBytes.HasValue && totalBytes.Value > 0 && copied != totalBytes.Value)
                    throw new InvalidDataException("更新文件下载不完整，请重试。");
                if (!String.IsNullOrEmpty(expectedSha256)) {
                    var sb = new StringBuilder(64);
                    foreach (byte b in sha.Hash) sb.Append(b.ToString("x2"));
                    if (!String.Equals(sb.ToString(), expectedSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("更新文件 SHA-256 校验失败，已取消安装。");
                }
            }
        }
    }
}

internal static class AppSelfUpdater
{
    private const int MinimumExecutableBytes = 64 * 1024;
    private const int DefaultMinimumReleaseBytes = 1024 * 1024;

    internal static void ValidateTargetDirectoryWritable(string exePath)
    {
        if (String.IsNullOrWhiteSpace(exePath))
            throw new InvalidOperationException("无法确定当前程序路径。");
        string directory = Path.GetDirectoryName(Path.GetFullPath(exePath));
        if (String.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            throw new DirectoryNotFoundException("当前程序目录不存在。");
        string probe = Path.Combine(directory, ".switchbox-write-probe-" + Guid.NewGuid().ToString("N") + ".tmp");
        try {
            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                stream.WriteByte(0);
            }
        } finally {
            try { if (File.Exists(probe)) File.Delete(probe); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    internal static void ValidateDownloadedExecutable(string filePath, string expectedVersion, string expectedProductName)
    {
        ValidateDownloadedExecutable(filePath, expectedVersion, expectedProductName, DefaultMinimumReleaseBytes);
    }

    internal static void ValidateDownloadedExecutable(string filePath, string expectedVersion, string expectedProductName, int minimumBytes)
    {
        if (String.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            throw new InvalidDataException("更新文件不存在或未完成下载。");
        int floor = minimumBytes > 0 ? minimumBytes : MinimumExecutableBytes;
        var info = new FileInfo(filePath);
        if (info.Length < floor)
            throw new InvalidDataException("更新文件体积异常，已取消安装。");
        byte[] header = new byte[2];
        using (var stream = File.OpenRead(filePath)) {
            if (stream.Read(header, 0, 2) != 2 || header[0] != 0x4D || header[1] != 0x5A)
                throw new InvalidDataException("更新文件不是有效的 Windows 可执行程序。");
        }
        var versionInfo = FileVersionInfo.GetVersionInfo(filePath);
        if (!String.IsNullOrWhiteSpace(expectedProductName) &&
            !String.Equals((versionInfo.ProductName ?? "").Trim(), expectedProductName.Trim(), StringComparison.OrdinalIgnoreCase)) {
            throw new InvalidDataException("更新文件产品标识不匹配，已取消安装。");
        }
        if (!String.IsNullOrWhiteSpace(expectedVersion)) {
            string actual = versionInfo.ProductVersion ?? versionInfo.FileVersion ?? "";
            if (!VersionsMatchCore(actual, expectedVersion)) {
                throw new InvalidDataException("更新文件版本号不匹配（期望 " + expectedVersion + "，实际 " + actual + "）。");
            }
        }
    }

    internal static bool VersionsMatchCore(string actual, string expected)
    {
        int[] a = ParseCoreTuple(actual);
        int[] b = ParseCoreTuple(expected);
        if (a == null || b == null) return false;
        return a[0] == b[0] && a[1] == b[1] && a[2] == b[2];
    }

    private static int[] ParseCoreTuple(string value)
    {
        if (String.IsNullOrWhiteSpace(value)) return null;
        string trimmed = value.Trim();
        if (trimmed.StartsWith("v", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed.Substring(1);
        int dash = trimmed.IndexOf('-');
        if (dash >= 0) trimmed = trimmed.Substring(0, dash);
        string[] parts = trimmed.Split('.');
        if (parts.Length < 3) return null;
        int major, minor, patch;
        if (!Int32.TryParse(parts[0], out major) || !Int32.TryParse(parts[1], out minor) || !Int32.TryParse(parts[2], out patch))
            return null;
        return new[] { major, minor, patch };
    }

    internal static string ApplyInPlaceAndRelaunch(string currentExePath, string stagedExePath, int currentPid, bool relaunch)
    {
        string target = Path.GetFullPath(currentExePath);
        string staged = Path.GetFullPath(stagedExePath);
        if (!File.Exists(target)) throw new FileNotFoundException("当前程序文件不存在。", target);
        if (!File.Exists(staged)) throw new FileNotFoundException("待安装更新文件不存在。", staged);

        string backup = target + ".old";
        if (File.Exists(backup)) {
            try { File.Delete(backup); }
            catch (IOException) { backup = target + ".old." + currentPid; }
            catch (UnauthorizedAccessException) { backup = target + ".old." + currentPid; }
        }
        if (File.Exists(backup)) {
            backup = target + ".old." + currentPid + "." + Guid.NewGuid().ToString("N").Substring(0, 6);
        }

        File.Move(target, backup);
        try {
            File.Move(staged, target);
        } catch {
            try {
                if (!File.Exists(target) && File.Exists(backup))
                    File.Move(backup, target);
            } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }

        if (relaunch) {
            string args = "--wait-pid " + currentPid + " --cleanup-old \"" + backup + "\" --after-update";
            var start = new ProcessStartInfo(target, args) {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(target)
            };
            Process.Start(start);
        }
        return backup;
    }

    // Older updaters replace the versioned download in place. Normalize only their own
    // post-update launch, never arbitrary portable copies or an existing sibling.
    internal static string StableName(string current)
    {
        if(!Brand.CpaOnly || !Regex.IsMatch(Path.GetFileName(current),@"\ACPAplusQuota-\d+\.\d+\.\d+(?:-beta)?\.exe\z",RegexOptions.IgnoreCase))return null;
        string stable=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(current)),"CPAplusQuota.exe");
        return File.Exists(stable)?null:stable;
    }

    internal static bool NormalizeUpdatedName(string current)
    {
        string target=StableName(current);
        if(target==null)return false;
        try {
            bool startup=StartupRegistration.Enabled;
            File.Move(current,target);
            try {
                if(startup)StartupRegistration.Redirect(current,target);
                Process.Start(new ProcessStartInfo(target,"--wait-pid "+Process.GetCurrentProcess().Id+" --after-update") {
                    UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(target)
                });
                return true;
            } catch {
                File.Move(target,current);
                if(startup)StartupRegistration.Redirect(target,current);
                throw;
            }
        } catch(IOException) {return false;}
        catch(UnauthorizedAccessException) {return false;}
        catch(System.ComponentModel.Win32Exception) {return false;}
        catch(System.Security.SecurityException) {return false;}
    }

    internal static void HandleStartupArgs(string[] args, string currentExePath)
    {
        if (String.IsNullOrWhiteSpace(currentExePath)) return;
        string fullExe;
        try { fullExe = Path.GetFullPath(currentExePath); }
        catch (ArgumentException) { return; }

        if (args != null) {
            for (int i = 0; i < args.Length - 1; i++) {
                if (args[i] == "--wait-pid") {
                    int pid;
                    if (Int32.TryParse(args[i + 1], out pid) && pid > 0) {
                        WaitForProcessExit(pid, 10000);
                    }
                    i++;
                } else if (args[i] == "--cleanup-old") {
                    TryDeleteOldSibling(fullExe, args[i + 1], 10);
                    i++;
                }
            }
        }
        SweepStaleUpdateFiles(fullExe);
    }

    private static void WaitForProcessExit(int pid, int timeoutMs)
    {
        try {
            using (var process = Process.GetProcessById(pid)) {
                process.WaitForExit(timeoutMs);
            }
        } catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    internal static bool TryDeleteOldSibling(string currentExePath, string candidatePath, int attempts)
    {
        if (String.IsNullOrWhiteSpace(currentExePath) || String.IsNullOrWhiteSpace(candidatePath))
            return false;
        string exeFull, candidateFull;
        try {
            exeFull = Path.GetFullPath(currentExePath);
            candidateFull = Path.GetFullPath(candidatePath);
        } catch (ArgumentException) { return false; }

        string exeDir = Path.GetDirectoryName(exeFull);
        string candidateDir = Path.GetDirectoryName(candidateFull);
        string exeName = Path.GetFileName(exeFull);
        string candidateName = Path.GetFileName(candidateFull);
        if (!String.Equals(exeDir, candidateDir, StringComparison.OrdinalIgnoreCase)) return false;
        if (!candidateName.StartsWith(exeName + ".old", StringComparison.OrdinalIgnoreCase)) return false;

        int tries = attempts > 0 ? attempts : 1;
        for (int i = 0; i < tries; i++) {
            if (!File.Exists(candidateFull)) return true;
            try {
                File.Delete(candidateFull);
                return true;
            } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (i < tries - 1) Thread.Sleep(200);
        }
        return !File.Exists(candidateFull);
    }

    private static void SweepStaleUpdateFiles(string currentExePath)
    {
        string dir = Path.GetDirectoryName(currentExePath);
        string exeName = Path.GetFileName(currentExePath);
        if (String.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        try {
            foreach (string path in Directory.GetFiles(dir, exeName + ".old*")) {
                TryDeleteOldSibling(currentExePath, path, 1);
            }
            foreach (string path in Directory.GetFiles(dir, "." + exeName + ".update-*.tmp")) {
                try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        } catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
