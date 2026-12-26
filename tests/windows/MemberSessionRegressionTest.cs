using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

internal static class MemberSessionRegressionTest
{
    private const string Origin = "https://members.example.invalid";
    private const string Tokens = @"{""access_token"":""fixture-access"",""refresh_token"":""fixture-refresh"",""expires_in"":3600}";
    private sealed class Fixture : HttpMessageHandler
    {
        internal readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> Replies =
            new Queue<Func<HttpRequestMessage, HttpResponseMessage>>();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            Check(request.RequestUri.GetLeftPart(UriPartial.Authority) == Origin, "origin scoped");
            return Task.FromResult(Replies.Dequeue()(request));
        }

        internal void Reply(HttpMethod method, string path, string data, string bearer = null, int status = 200)
        {
            Replies.Enqueue(request => {
                Check(request.Method == method && request.RequestUri.AbsolutePath == "/api/v1" + path, "expected " + path);
                Check((request.Headers.Authorization == null ? null : request.Headers.Authorization.Parameter) == bearer,
                    "authorization scope for " + path);
                return new HttpResponseMessage((HttpStatusCode)status) {
                    Content = new StringContent("{\"code\":0,\"data\":" + data + "}")
                };
            });
        }
    }

    private static void Check(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
        Console.WriteLine("PASS " + detail);
    }

    private static async Task Run()
    {
        var fixture = new Fixture();
        var token = CancellationToken.None;
        string saved = null;
        fixture.Reply(HttpMethod.Post, "/auth/login", @"{""requires_2fa"":true,""temp_token"":""fixture-challenge""}");
        fixture.Reply(HttpMethod.Post, "/auth/login/2fa", Tokens);
        fixture.Reply(HttpMethod.Get, "/team-budget/balance", @"{""balance"":{""limit"":1000,""available"":754,""frozen"":100,""reserved"":25,""starts_at"":""2026-11-23T08:00:00+08:00"",""ends_at"":""2026-11-30T08:00:00+08:00""}}", "fixture-access");
        fixture.Reply(HttpMethod.Get, "/team-budget/balance", "null", "fixture-access", 401);
        fixture.Reply(HttpMethod.Post, "/auth/refresh", Tokens.Replace("fixture-", "rotated-"));
        fixture.Reply(HttpMethod.Get, "/team-budget/balance", "null", "rotated-access", 404);
        fixture.Reply(HttpMethod.Get, "/team-budget", "null", "rotated-access", 404);
        fixture.Reply(HttpMethod.Get, "/keys/codex-devices", @"{""items"":[{""id"":42},{""id"":43}],""pages"":1}", "rotated-access");
        fixture.Reply(HttpMethod.Get, "/team-budget", "null", "rotated-access", 404);
        fixture.Reply(HttpMethod.Post, "/auth/logout", "{}");
        using (var client = new Sub2QuotaApi(fixture, Origin, () => saved, value => saved = value))
        {
            string challenge = await client.SignInAsync("member@example.invalid", "fixture-password", token);
            Check(challenge == "fixture-challenge" && saved == null, "MFA precedes session persistence");
            await client.CompleteSignInAsync(challenge, "123456", token);
            Check(saved == "fixture-refresh" && client.HasSession(), "only refresh token persisted");
            var quota = (await client.ReadAsync(token)).accounts.Single();
            Check(quota.weekly.remainingPercent == 75 && quota.fiveHour == null, "member allowance and no fabricated quota window");
            var unallocated = (await client.ReadAsync(token)).accounts.Single();
            Check(saved == "rotated-refresh" && unallocated.weekly == null, "401 rotates refresh and unallocated remains explicit");
            var devices = await client.CodexOptionsAsync(token);
            Check(devices.Select(device => device.Id).SequenceEqual(new long[] {42, 43}),
                "device chooser keeps eligible device identities");
            bool bindingsCleared = false;
            await client.ForgetAsync(token, () => bindingsCleared = true);
            Check(bindingsCleared && saved == null && fixture.Replies.Count == 0, "sign-out removes member session and device binding");
        }

        // Run-mode detection from root config.toml
        Check(CodexDefaultProfile.DetectRunMode(false, "model_provider = \"sub2-team\"") == CodexRunMode.Stopped, "stopped codex returns Stopped");
        Check(CodexDefaultProfile.DetectRunMode(true, "model_provider = \"sub2-team\"\n") == CodexRunMode.Team, "legacy sub2-team provider returns Team");
        Check(CodexDefaultProfile.DetectRunMode(true, "model_provider = \"openai\"\nopenai_base_url = \"https://cpa.example.invalid/v1\"\n") == CodexRunMode.Team, "Cockpit openai_base_url returns Team");
        Check(CodexDefaultProfile.DetectRunMode(true, "model_provider = \"openai\"\nopenai_base_url = \"https://api.openai.com/v1\"\n") == CodexRunMode.Official, "official api.openai.com base_url returns Official");
        Check(CodexDefaultProfile.DetectRunMode(true, "model_provider = \"openai\"\n[foo]\nmodel_provider = \"sub2-team\"\nopenai_base_url = \"https://cpa.example.invalid/v1\"\n") == CodexRunMode.Official, "root provider/base_url ignores table sections");
        Check(CodexDefaultProfile.DetectRunMode(true, "# model_provider = \"sub2-team\"\n") == CodexRunMode.Official, "commented provider ignored");
        Check(CodexDefaultProfile.DetectRunMode(true, "") == CodexRunMode.Official, "empty config returns Official when running");

        // Windows version parsing & comparison
        Check(Sub2QuotaApi.ParseWindowsVersion("https://sub2.ecanda.top/downloads/SwitchboxQuota-0.1.57-beta.exe") == "0.1.57-beta", "parse full redirect URL");
        Check(Sub2QuotaApi.ParseWindowsVersion("/downloads/SwitchboxQuota-0.2.0.exe") == "0.2.0", "parse relative exe path");
        Check(Sub2QuotaApi.ParseWindowsVersion("/downloads/other.zip") == null, "non-matching path returns null");
        Check(!Sub2QuotaApi.IsNewerVersion("0.1.56-beta", "0.1.56"), "same version with beta suffix is not newer");
        Check(Sub2QuotaApi.IsNewerVersion("0.1.57-beta", "0.1.56-beta"), "higher patch is newer");
        Check(Sub2QuotaApi.IsNewerVersion("0.2.0-beta", "0.1.99-beta"), "higher minor is newer");
        Check(!Sub2QuotaApi.IsNewerVersion("0.1.55-beta", "0.1.56-beta"), "lower patch is not newer");

        // Update check redirect + Cookie header + 401 refresh retry
        var updateFixture = new Fixture();
        string updateRefresh = "upd-refresh";
        updateFixture.Reply(HttpMethod.Post, "/auth/refresh", Tokens.Replace("fixture-", "upd1-"));
        updateFixture.Replies.Enqueue(request => {
            Check(request.RequestUri.AbsolutePath == "/downloads/SwitchboxQuota-0.1.21-beta.exe", "update probe hits stable redirect");
            Check(request.Headers.Contains("Cookie") && request.Headers.GetValues("Cookie").Single() == "sb_dl_token=upd1-access", "update probe sends sb_dl_token cookie");
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        });
        updateFixture.Reply(HttpMethod.Post, "/auth/refresh", Tokens.Replace("fixture-", "upd2-"));
        updateFixture.Replies.Enqueue(request => {
            Check(request.Headers.GetValues("Cookie").Single() == "sb_dl_token=upd2-access", "update probe retries with refreshed cookie");
            var reply = new HttpResponseMessage(HttpStatusCode.Found);
            reply.Headers.Location = new Uri(Origin + "/downloads/SwitchboxQuota-0.1.57-beta.exe");
            return reply;
        });
        using (var updateClient = new Sub2QuotaApi(updateFixture, Origin, () => updateRefresh, value => updateRefresh = value))
        {
            string latest = await updateClient.LatestWindowsVersionAsync(token);
            Check(latest == "0.1.57-beta" && updateRefresh == "upd2-refresh" && updateFixture.Replies.Count == 0, "update check parses 302 after 401 refresh");
        }

        // DownloadLatestWindowsAsync: 302 + cookie + 401 retry + cross-origin reject + exact bytes
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "switchbox-upd-test-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(tempDir);
        try {
            byte[] payload = System.Text.Encoding.ASCII.GetBytes("MZ" + new string('X', 200));
            var dlFixture = new Fixture();
            string dlRefresh = "dl-refresh";
            dlFixture.Reply(HttpMethod.Post, "/auth/refresh", Tokens.Replace("fixture-", "dl1-"));
            dlFixture.Replies.Enqueue(request => {
                Check(request.RequestUri.AbsolutePath == "/downloads/SwitchboxQuota-0.1.21-beta.exe", "download probe hits stable redirect");
                var reply = new HttpResponseMessage(HttpStatusCode.Found);
                reply.Headers.Location = new Uri(Origin + "/downloads/SwitchboxQuota-0.1.57-beta.exe");
                return reply;
            });
            dlFixture.Replies.Enqueue(request => {
                Check(request.RequestUri.AbsolutePath == "/downloads/SwitchboxQuota-0.1.57-beta.exe", "download hits redirected asset");
                Check(request.Headers.GetValues("Cookie").Single() == "sb_dl_token=dl1-access", "download sends cookie");
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            });
            dlFixture.Reply(HttpMethod.Post, "/auth/refresh", Tokens.Replace("fixture-", "dl2-"));
            dlFixture.Replies.Enqueue(request => {
                var reply = new HttpResponseMessage(HttpStatusCode.Found);
                reply.Headers.Location = new Uri(Origin + "/downloads/SwitchboxQuota-0.1.57-beta.exe");
                return reply;
            });
            dlFixture.Replies.Enqueue(request => {
                Check(request.Headers.GetValues("Cookie").Single() == "sb_dl_token=dl2-access", "download retries with refreshed cookie");
                return new HttpResponseMessage(HttpStatusCode.OK) {
                    Content = new ByteArrayContent(payload)
                };
            });
            string stagedPath = System.IO.Path.Combine(tempDir, "staged.tmp");
            int lastPct = -1;
            using (var dlClient = new Sub2QuotaApi(dlFixture, Origin, () => dlRefresh, value => dlRefresh = value)) {
                string ver = await dlClient.DownloadLatestWindowsAsync(stagedPath, "0.1.57-beta", pct => lastPct = pct, token);
                Check(ver == "0.1.57-beta" && lastPct == 100 && System.IO.File.ReadAllBytes(stagedPath).SequenceEqual(payload) && dlFixture.Replies.Count == 0,
                    "authenticated download streams exact bytes after 401 refresh");
            }

            // Cross-origin redirect must be rejected
            var evilFixture = new Fixture();
            string evilRefresh = "evil-refresh";
            evilFixture.Reply(HttpMethod.Post, "/auth/refresh", Tokens.Replace("fixture-", "evil-"));
            evilFixture.Replies.Enqueue(request => {
                var reply = new HttpResponseMessage(HttpStatusCode.Found);
                reply.Headers.Location = new Uri("https://evil.example.invalid/downloads/SwitchboxQuota-0.1.57-beta.exe");
                return reply;
            });
            using (var evilClient = new Sub2QuotaApi(evilFixture, Origin, () => evilRefresh, value => evilRefresh = value)) {
                bool rejected = false;
                try {
                    await evilClient.DownloadLatestWindowsAsync(System.IO.Path.Combine(tempDir, "evil.tmp"), "0.1.57-beta", null, token);
                } catch (InvalidOperationException) { rejected = true; }
                Check(rejected, "cross-origin update redirect rejected");
            }

            // ValidateDownloadedExecutable: reject non-MZ, truncated, and mismatched version; accept own test exe
            string badFile = System.IO.Path.Combine(tempDir, "bad.exe");
            System.IO.File.WriteAllText(badFile, "not an exe");
            bool badRejected = false;
            try { AppSelfUpdater.ValidateDownloadedExecutable(badFile, "0.1.57-beta", "", 4); }
            catch (System.IO.InvalidDataException) { badRejected = true; }
            Check(badRejected, "validator rejects non-MZ file");

            string selfExe = typeof(MemberSessionRegressionTest).Assembly.Location;
            string copyOld = System.IO.Path.Combine(tempDir, "App.exe");
            string copyNew = System.IO.Path.Combine(tempDir, "App.new.tmp");
            System.IO.File.Copy(selfExe, copyOld);
            System.IO.File.Copy(selfExe, copyNew);
            string expectedSelfVer = System.Diagnostics.FileVersionInfo.GetVersionInfo(selfExe).ProductVersion;
            AppSelfUpdater.ValidateDownloadedExecutable(copyNew, expectedSelfVer, "", 1024);
            Check(true, "validator accepts valid MZ executable with matching version");

            bool mismatchRejected = false;
            try { AppSelfUpdater.ValidateDownloadedExecutable(copyNew, "9.9.9-beta", "", 1024); }
            catch (System.IO.InvalidDataException) { mismatchRejected = true; }
            Check(mismatchRejected, "validator rejects version mismatch");

            // Atomic in-place swap & cleanup safety check
            string backup = AppSelfUpdater.ApplyInPlaceAndRelaunch(copyOld, copyNew, 12345, false);
            Check(System.IO.File.Exists(copyOld) && System.IO.File.Exists(backup) && !System.IO.File.Exists(copyNew),
                "in-place atomic swap replaces executable and creates backup");

            string outsideFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "switchbox-outside-" + Guid.NewGuid().ToString("N") + ".old");
            System.IO.File.WriteAllText(outsideFile, "keep");
            try {
                bool deletedOutside = AppSelfUpdater.TryDeleteOldSibling(copyOld, outsideFile, 1);
                Check(!deletedOutside && System.IO.File.Exists(outsideFile), "cleanup refuses files outside exe directory");
            } finally {
                if (System.IO.File.Exists(outsideFile)) System.IO.File.Delete(outsideFile);
            }

            AppSelfUpdater.HandleStartupArgs(new[] { "--cleanup-old", backup }, copyOld);
            Check(!System.IO.File.Exists(backup), "startup cleanup deletes old sibling backup");

            // CPA public GitHub Releases updater parser & redirect host allowlist
            string fakeReleases = "[" +
                "{\"tag_name\":\"cpa-windows-v0.1.9-beta\",\"draft\":false,\"assets\":[{\"name\":\"CPAplusQuota-0.1.9-beta.exe\",\"browser_download_url\":\"https://github.com/WanDa249/CPAplus-Quota/releases/download/cpa-windows-v0.1.9-beta/CPAplusQuota-0.1.9-beta.exe\"}]}," +
                "{\"tag_name\":\"cpa-windows-v0.1.99-beta\",\"draft\":true,\"assets\":[{\"name\":\"CPAplusQuota-0.1.99-beta.exe\",\"browser_download_url\":\"https://github.com/WanDa249/CPAplus-Quota/releases/download/cpa-windows-v0.1.99-beta/CPAplusQuota-0.1.99-beta.exe\"}]}," +
                "{\"tag_name\":\"cpa-windows-v0.1.10-beta\",\"draft\":false,\"assets\":[{\"name\":\"CPAplusQuota-0.1.10-beta.exe\",\"browser_download_url\":\"https://github.com/WanDa249/CPAplus-Quota/releases/download/cpa-windows-v0.1.10-beta/CPAplusQuota-0.1.10-beta.exe\"},{\"name\":\"SHA256SUMS.txt\",\"browser_download_url\":\"https://github.com/WanDa249/CPAplus-Quota/releases/download/cpa-windows-v0.1.10-beta/SHA256SUMS.txt\"}]}," +
                "{\"tag_name\":\"cpa-macos-v0.2.0-beta\",\"draft\":false,\"assets\":[{\"name\":\"CPAplusQuota-0.2.0-beta-macos-universal-UNSIGNED.zip\",\"browser_download_url\":\"https://github.com/WanDa249/CPAplus-Quota/releases/download/cpa-macos-v0.2.0-beta/CPAplusQuota-0.2.0-beta-macos-universal-UNSIGNED.zip\"}]}" +
            "]";
            var parsedRel = CpaPublicUpdater.ParseLatestWindowsRelease(fakeReleases);
            Check(parsedRel != null && parsedRel.Version == "0.1.10-beta" && parsedRel.AssetName == "CPAplusQuota-0.1.10-beta.exe" && parsedRel.ChecksumsUrl != null,
                "CPA public release parser selects highest non-draft cpa-windows-v* release");
            string fakeSums = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  CPAplusQuota-0.1.9-beta.exe\n" +
                              "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb *CPAplusQuota-0.1.10-beta.exe\n";
            Check(CpaPublicUpdater.ParseSha256ForFile(fakeSums, "CPAplusQuota-0.1.10-beta.exe") == new string('b', 64),
                "CPA public SHA256SUMS parser extracts matching asset hash");
            Check(CpaPublicUpdater.IsAllowedDownloadUri(new Uri("https://github.com/WanDa249/CPAplus-Quota/releases/download/v1/a.exe")),
                "github.com HTTPS download URL allowed");
            Check(CpaPublicUpdater.IsAllowedDownloadUri(new Uri("https://release-assets.githubusercontent.com/github-production-release-asset/123")),
                "githubusercontent.com HTTPS download URL allowed");
            Check(!CpaPublicUpdater.IsAllowedDownloadUri(new Uri("http://github.com/a.exe")) &&
                  !CpaPublicUpdater.IsAllowedDownloadUri(new Uri("https://evil.example.invalid/a.exe")) &&
                  !CpaPublicUpdater.IsAllowedDownloadUri(new Uri("https://user:pass@github.com/a.exe")),
                "non-HTTPS, non-GitHub, and userinfo URLs rejected");

            string fakeAtom = "<feed><entry><link href=\"https://github.com/WanDa249/CPAplus-Quota/releases/tag/cpa-windows-v0.1.10-beta\"/></entry>" +
                              "<entry><link href=\"https://github.com/WanDa249/CPAplus-Quota/releases/tag/cpa-windows-v0.1.11-beta\"/></entry>" +
                              "<entry><link href=\"https://github.com/WanDa249/CPAplus-Quota/releases/tag/cpa-macos-v0.9.0-beta\"/></entry></feed>";
            var atomRel = CpaPublicUpdater.ParseLatestWindowsReleaseFromAtom(fakeAtom);
            Check(atomRel != null && atomRel.Version == "0.1.11-beta" &&
                  atomRel.DownloadUrl.EndsWith("/cpa-windows-v0.1.11-beta/CPAplusQuota-0.1.11-beta.exe") &&
                  atomRel.ChecksumsUrl.EndsWith("/cpa-windows-v0.1.11-beta/SHA256SUMS.txt"),
                "CPA Atom fallback parser extracts highest cpa-windows-v* release");
            Check(CpaPublicUpdater.IsNewerVersion("0.1.11", "0.1.11-beta") &&
                  !CpaPublicUpdater.IsNewerVersion("0.1.11-beta", "0.1.11") &&
                  CpaPublicUpdater.IsNewerVersion("0.1.11-beta.2", "0.1.11-beta.1"),
                "CPA version comparator handles stable over beta and suffix ordering");
        } finally {
            try { if (System.IO.Directory.Exists(tempDir)) System.IO.Directory.Delete(tempDir, true); } catch (System.IO.IOException) { }
        }
    }

    public static void Main()
    {
        try { Run().GetAwaiter().GetResult(); } catch (Exception error) { Console.Error.WriteLine(error.Message); Environment.ExitCode = 1; }
    }
}
