using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal static class ModelCatalogRegressionTest
{
    private sealed class FakeCatalogHandler : HttpMessageHandler
    {
        private readonly string payload;
        internal FakeCatalogHandler(string payload) { this.payload = payload; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK);
            resp.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            return Task.FromResult(resp);
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception("ASSERT FAILED: " + message);
    }

    public static int Main()
    {
        // 1. SupportsRemoteCatalog must return false for modern Codex CLI versions (0.173.0, 0.177.4, etc.)
        Assert(!CodexConnection.SupportsRemoteCatalog("0.173.0"), "0.173.0 must use local model_catalog_json");
        Assert(!CodexConnection.SupportsRemoteCatalog("0.177.4"), "0.177.4 must use local model_catalog_json");
        Assert(!CodexConnection.SupportsRemoteCatalog("0.120.0"), "0.120.0 must use local model_catalog_json");
        Assert(!CodexConnection.SupportsRemoteCatalog("1.0.0"), "1.0.0 must use local model_catalog_json");

        // 2. CodexDefaultProfile.Team must emit Cockpit official-format config (model_provider = "openai" + openai_base_url + file store + model_catalog_json)
        string catalogPath = @"C:\Users\test\.codex\sub2-team.models.json";
        string helperPath = @"C:\Users\test\AppData\Local\CPAplusQuota\Codex\SwitchboxCredential-0.1.50.0.exe";
        bool remote = CodexConnection.SupportsRemoteCatalog("0.177.4");
        string teamToml = CodexDefaultProfile.Team(
            "model_provider = \"openai\"\nmodel = \"old\"\nmodel_reasoning_effort = \"high\"\n\n[mcp_servers.demo]\ncommand = \"echo\"\n",
            "gpt-5.4",
            "https://sub2.ecanda.top/v1",
            remote,
            catalogPath,
            helperPath
        );
        Assert(teamToml.Contains("model_provider = \"openai\""), "Team config must use official model_provider = openai:\n" + teamToml);
        Assert(teamToml.Contains("openai_base_url = \"https://sub2.ecanda.top/v1\""), "Team config missing openai_base_url:\n" + teamToml);
        Assert(teamToml.Contains("cli_auth_credentials_store = \"file\""), "Team config missing cli_auth_credentials_store = file:\n" + teamToml);
        Assert(teamToml.Contains("model_catalog_json = \"C:\\\\Users\\\\test\\\\.codex\\\\sub2-team.models.json\""),
            "Team config missing model_catalog_json:\n" + teamToml);
        Assert(!teamToml.Contains("model_catalog_url"), "Team config must NOT contain model_catalog_url:\n" + teamToml);
        Assert(!teamToml.Contains("\\/"), "Team config must NOT contain TOML-invalid escaped slashes:\n" + teamToml);
        Assert(!teamToml.Contains("sub2-team\""), "Team config must NOT use custom sub2-team provider:\n" + teamToml);
        Assert(teamToml.Contains("model_reasoning_effort = \"high\"") && teamToml.Contains("[mcp_servers.demo]"), "Team config must preserve user preferences and MCP servers:\n" + teamToml);

        // 3. CodexDefaultProfile.Official cleanly strips openai_base_url, model_catalog_json, cli_auth_credentials_store
        string officialToml = CodexDefaultProfile.Official(teamToml);
        Assert(!officialToml.Contains("model_catalog_json"), "Official config should strip model_catalog_json:\n" + officialToml);
        Assert(!officialToml.Contains("openai_base_url"), "Official config should strip openai_base_url:\n" + officialToml);
        Assert(!officialToml.Contains("cli_auth_credentials_store"), "Official config should strip cli_auth_credentials_store:\n" + officialToml);
        Assert(officialToml.Contains("forced_login_method = \"chatgpt\""), "Official config missing chatgpt login:\n" + officialToml);
        Assert(officialToml.Contains("[mcp_servers.demo]"), "Official config must preserve user MCP servers:\n" + officialToml);

        // 4. CodexConnection.RefreshAsync writes BOTH local catalog file and config.toml with model_catalog_json
        string tempDir = Path.Combine(Path.GetTempPath(), "switchbox-win-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try {
            string fakeApp = Path.Combine(tempDir, "ChatGPT.exe");
            File.WriteAllText(fakeApp, "stub");
            string fakeCli = Path.Combine(tempDir, "codex.exe");
            File.WriteAllText(fakeCli, "stub");

            var conn = new CodexConnection(tempDir, "https://sub2.ecanda.top");
            string sampleJson = "{\"models\":[{\"slug\":\"gpt-5.4\",\"visibility\":\"list\"}]}";
            string chosenModel = conn.RefreshAsync("sk-test-synthetic-0000000000000000", "0.177.4", new FakeCatalogHandler(sampleJson), CancellationToken.None)
                .GetAwaiter().GetResult();
            Assert(chosenModel == "gpt-5.4", "Expected gpt-5.4, got " + chosenModel);
            string writtenConfig = File.ReadAllText(Path.Combine(tempDir, "sub2-team.config.toml"));
            string writtenCatalog = File.ReadAllText(Path.Combine(tempDir, "sub2-team.models.json"));
            Assert(writtenCatalog == sampleJson, "Catalog file mismatch");
            Assert(writtenConfig.Contains("model_catalog_json = "), "Saved config.toml missing model_catalog_json:\n" + writtenConfig);
            Assert(!writtenConfig.Contains("model_catalog_url"), "Saved config.toml must NOT contain model_catalog_url:\n" + writtenConfig);

            // 5. CodexDesktop overrides must pass -c model_catalog_json=... and NOT model_catalog_url
            var desktop = new CodexDesktop(tempDir, fakeCli, fakeApp, "sk-test-synthetic-0000000000000000", "gpt-5.4", "https://sub2.ecanda.top/v1", remote);
            var overridesField = typeof(CodexDesktop).GetField("overrides", BindingFlags.Instance | BindingFlags.NonPublic);
            var overrides = (string[])overridesField.GetValue(desktop);
            string joined = string.Join(" ", overrides);
            Assert(joined.Contains("model_catalog_json="), "CodexDesktop overrides missing model_catalog_json: " + joined);
            Assert(!joined.Contains("model_catalog_url"), "CodexDesktop overrides must NOT contain model_catalog_url: " + joined);

            // 6. Prerelease client_version is preserved and supported_in_api:false entries are filtered out
            string mixedJson = "{\"models\":[{\"slug\":\"gpt-hidden\",\"visibility\":\"hide\"},{\"slug\":\"gpt-no-api\",\"visibility\":\"list\",\"supported_in_api\":false},{\"slug\":\"gpt-ok\",\"visibility\":\"list\",\"supported_in_api\":true}]}";
            string filteredModel = conn.RefreshAsync("sk-test-synthetic-0000000000000000", "0.179.0-alpha.5.1", new FakeCatalogHandler(mixedJson), CancellationToken.None)
                .GetAwaiter().GetResult();
            Assert(filteredModel == "gpt-ok", "Expected gpt-ok after filtering, got " + filteredModel);
            string filteredCatalog = File.ReadAllText(Path.Combine(tempDir, "sub2-team.models.json"));
            Assert(!filteredCatalog.Contains("gpt-no-api") && !filteredCatalog.Contains("gpt-hidden") && filteredCatalog.Contains("gpt-ok"),
                "Filtered catalog mismatch: " + filteredCatalog);

            // 7. sub2-team.config.toml includes requires_openai_auth = false and shell_environment_policy
            Assert(writtenConfig.Contains("requires_openai_auth = false"), "Saved config.toml missing requires_openai_auth = false:\n" + writtenConfig);
            Assert(writtenConfig.Contains("[shell_environment_policy]") && writtenConfig.Contains("SUB2_CODEX_API_KEY"),
                "Saved config.toml missing shell_environment_policy:\n" + writtenConfig);

            // 8. Official() strips stale cli_auth_credentials_store; Team() sets Cockpit file store
            string staleToml = "model = \"old\"\ncli_auth_credentials_store = \"ephemeral\"\n";
            string officialClean = CodexDefaultProfile.Official(staleToml);
            Assert(!officialClean.Contains("cli_auth_credentials_store"), "Official() must strip stale cli_auth_credentials_store:\n" + officialClean);
            string teamClean = CodexDefaultProfile.Team(staleToml, "gpt-5.4", "https://sub2.ecanda.top/v1", false, catalogPath, helperPath);
            Assert(teamClean.Contains("cli_auth_credentials_store = \"file\"") && !teamClean.Contains("ephemeral"),
                "Team() must replace stale ephemeral store with Cockpit file store:\n" + teamClean);

            // 9. CodexDesktop overrides exclude API keys from shell_environment_policy
            Assert(joined.Contains("shell_environment_policy.exclude="), "CodexDesktop overrides missing shell_environment_policy.exclude: " + joined);

            // 10. PersonalLaunch strips auth/provider env vars
            string prevOpenAi = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
            string prevBase = Environment.GetEnvironmentVariable("OPENAI_BASE_URL");
            string prevCodexKey = Environment.GetEnvironmentVariable("CODEX_API_KEY");
            string prevCodexTok = Environment.GetEnvironmentVariable("CODEX_ACCESS_TOKEN");
            try {
                Environment.SetEnvironmentVariable("OPENAI_API_KEY", "sk-leak");
                Environment.SetEnvironmentVariable("OPENAI_BASE_URL", "https://leak.invalid/v1");
                Environment.SetEnvironmentVariable("CODEX_API_KEY", "sk-leak2");
                Environment.SetEnvironmentVariable("CODEX_ACCESS_TOKEN", "tok-leak");
                var personalStart = CodexDesktop.PersonalLaunch(fakeApp, tempDir);
                Assert(!personalStart.EnvironmentVariables.ContainsKey("OPENAI_API_KEY"), "PersonalLaunch leaked OPENAI_API_KEY");
                Assert(!personalStart.EnvironmentVariables.ContainsKey("OPENAI_BASE_URL"), "PersonalLaunch leaked OPENAI_BASE_URL");
                Assert(!personalStart.EnvironmentVariables.ContainsKey("CODEX_API_KEY"), "PersonalLaunch leaked CODEX_API_KEY");
                Assert(!personalStart.EnvironmentVariables.ContainsKey("CODEX_ACCESS_TOKEN"), "PersonalLaunch leaked CODEX_ACCESS_TOKEN");
            } finally {
                Environment.SetEnvironmentVariable("OPENAI_API_KEY", prevOpenAi);
                Environment.SetEnvironmentVariable("OPENAI_BASE_URL", prevBase);
                Environment.SetEnvironmentVariable("CODEX_API_KEY", prevCodexKey);
                Environment.SetEnvironmentVariable("CODEX_ACCESS_TOKEN", prevCodexTok);
            }
            // 11. OpenAI /v1/models { data: [...] } filters out non-OpenAI / non-Codex models and orders newest Codex GPT models first
            string openAiJson = "{\"object\":\"list\",\"data\":[" +
                "{\"id\":\"codex-auto-review\",\"owned_by\":\"openai\"}," +
                "{\"id\":\"claude-sonnet-5-5-high\",\"owned_by\":\"anthropic\"}," +
                "{\"id\":\"gemini-4-argon-high\",\"owned_by\":\"google\"}," +
                "{\"id\":\"step-image-edit-2\",\"owned_by\":\"stepfun\"}," +
                "{\"id\":\"gpt-image-2\",\"owned_by\":\"openai\"}," +
                "{\"id\":\"gpt-6-chat-thinking\",\"owned_by\":\"openai\"}," +
                "{\"id\":\"gpt-oss-120b-medium\",\"owned_by\":\"openai\"}," +
                "{\"id\":\"gpt-5.3-codex\",\"owned_by\":\"openai\"}," +
                "{\"id\":\"gpt-5.4\",\"owned_by\":\"openai\"}," +
                "{\"id\":\"gpt-5.4\",\"owned_by\":\"openai\"}," +
                "{\"id\":\"bad model\",\"owned_by\":\"openai\"}]}";
            string openAiChosen = conn.RefreshAsync("sk-test-synthetic-0000000000000000", "0.177.4", new FakeCatalogHandler(openAiJson), CancellationToken.None)
                .GetAwaiter().GetResult();
            Assert(openAiChosen == "gpt-5.4", "Expected gpt-5.4 from OpenAI data list, got " + openAiChosen);
            string openAiCatalog = File.ReadAllText(Path.Combine(tempDir, "sub2-team.models.json"));
            Assert(openAiCatalog.Contains("\"models\"") && openAiCatalog.Contains("\"slug\":\"gpt-5.4\"") && openAiCatalog.Contains("\"slug\":\"gpt-5.3-codex\"") &&
                   openAiCatalog.Contains("\"display_name\":\"GPT-5.4\"") && openAiCatalog.Contains("\"effort\":\"xhigh\"") &&
                   openAiCatalog.Contains("\"shell_type\":\"shell_command\"") && openAiCatalog.Contains("\"truncation_policy\"") &&
                   !openAiCatalog.Contains("claude-sonnet") && !openAiCatalog.Contains("gemini-4") && !openAiCatalog.Contains("step-image") &&
                   !openAiCatalog.Contains("gpt-image-2") && !openAiCatalog.Contains("gpt-6-chat-thinking") &&
                   !openAiCatalog.Contains("gpt-oss-120b") && !openAiCatalog.Contains("codex-auto-review") && !openAiCatalog.Contains("bad model"),
                "Synthesized OpenAI catalog invalid: " + openAiCatalog);

            // 12. Empty OpenAI /v1/models fails safely without overwriting previous catalog
            bool emptyThrew = false;
            try {
                conn.RefreshAsync("sk-test-synthetic-0000000000000000", "0.177.4", new FakeCatalogHandler("{\"object\":\"list\",\"data\":[]}"), CancellationToken.None)
                    .GetAwaiter().GetResult();
            } catch (CodexSetupException) { emptyThrew = true; }
            Assert(emptyThrew, "Empty OpenAI /v1/models must throw CodexSetupException");
            Assert(File.ReadAllText(Path.Combine(tempDir, "sub2-team.models.json")) == openAiCatalog,
                "Failed OpenAI catalog refresh must preserve previous catalog");
            // 13. Cockpit auth.json backup/restore + zero-rewrite shared rollout history
            string cockpitHome = Path.Combine(tempDir, "cockpit-home");
            Directory.CreateDirectory(Path.Combine(cockpitHome, "sessions", "2026", "12", "26"));
            string rolloutPath = Path.Combine(cockpitHome, "sessions", "2026", "12", "26", "rollout-demo.jsonl");
            string rolloutBytes = "{\"type\":\"session_meta\",\"payload\":{\"id\":\"0191f2d4-3412-7123-8123-123456789abd\",\"model_provider\":\"openai\"}}\n";
            File.WriteAllText(rolloutPath, rolloutBytes, new UTF8Encoding(false));
            string officialAuthContent = "{\"auth_mode\":\"chatgpt\",\"tokens\":{\"access_token\":\"official-synthetic\"}}\n";
            File.WriteAllText(Path.Combine(cockpitHome, "auth.json"), officialAuthContent, new UTF8Encoding(false));

            // Switch Official -> CPA proxy (backs up official auth.json)
            CodexDefaultProfile.ApplyProxyConfigAndAuth(cockpitHome, "sk-cpa-synthetic-1",
                cfg => CodexDefaultProfile.Team(cfg, "gpt-5.4", "https://cpa.example.invalid/v1", false, Path.Combine(cockpitHome, "sub2-team.models.json")));
            string proxyAuth1 = File.ReadAllText(Path.Combine(cockpitHome, "auth.json"));
            Assert(proxyAuth1.Contains("\"auth_mode\": \"apikey\"") && proxyAuth1.Contains("sk-cpa-synthetic-1"), "Proxy auth.json mismatch: " + proxyAuth1);
            Assert(File.ReadAllText(Path.Combine(cockpitHome, "auth.official.backup.json")) == officialAuthContent, "Official auth backup mismatch");

            // Switch CPA proxy -> Switchbox proxy (must NOT overwrite official backup!)
            CodexDefaultProfile.ApplyProxyConfigAndAuth(cockpitHome, "sk-sub2-synthetic-2",
                cfg => CodexDefaultProfile.Team(cfg, "gpt-5.4", "https://sub2.example.invalid/v1", false, Path.Combine(cockpitHome, "sub2-team.models.json")));
            Assert(File.ReadAllText(Path.Combine(cockpitHome, "auth.json")).Contains("sk-sub2-synthetic-2"), "Second proxy switch did not update auth.json");
            Assert(File.ReadAllText(Path.Combine(cockpitHome, "auth.official.backup.json")) == officialAuthContent, "Repeated proxy switch overwrote official auth backup!");

            // Switch back to Official (restores exact official auth.json & cleans backup/marker)
            CodexDefaultProfile.ApplyOfficialConfigAndAuth(cockpitHome);
            Assert(File.ReadAllText(Path.Combine(cockpitHome, "auth.json")) == officialAuthContent, "Official auth.json not restored");
            Assert(!File.Exists(Path.Combine(cockpitHome, "auth.official.backup.json")), "Official backup file not cleaned up");
            Assert(!File.Exists(Path.Combine(cockpitHome, ".proxy-auth.sha256")), "Proxy marker not cleaned up");
            Assert(File.ReadAllText(rolloutPath) == rolloutBytes, "Rollout history was unexpectedly modified!");

            // 14. Brand new machine without official auth: proxy -> official removes proxy auth cleanly
            string freshHome = Path.Combine(tempDir, "fresh-home");
            CodexDefaultProfile.ApplyProxyConfigAndAuth(freshHome, "sk-cpa-fresh-1",
                cfg => CodexDefaultProfile.Team(cfg, "gpt-5.4", "https://cpa.example.invalid/v1", false, Path.Combine(freshHome, "sub2-team.models.json")));
            Assert(File.Exists(Path.Combine(freshHome, "auth.json")), "Fresh proxy auth.json missing");
            CodexDefaultProfile.ApplyOfficialConfigAndAuth(freshHome);
            Assert(!File.Exists(Path.Combine(freshHome, "auth.json")), "Fresh official switch leaked proxy auth.json");
            // 15. ProfileDesktopLaunch uses default Electron user-data-dir (single instance lock) and strips CODEX_ELECTRON_USER_DATA_PATH
            var profileStart = CodexDesktop.ProfileDesktopLaunch(fakeApp, freshHome);
            Assert(string.IsNullOrEmpty(profileStart.Arguments) || !profileStart.Arguments.Contains("--user-data-dir"),
                "ProfileDesktopLaunch must not pass split --user-data-dir: " + profileStart.Arguments);
            Assert(!profileStart.EnvironmentVariables.ContainsKey("CODEX_ELECTRON_USER_DATA_PATH"),
                "ProfileDesktopLaunch must not set CODEX_ELECTRON_USER_DATA_PATH");
            Assert(profileStart.EnvironmentVariables["CODEX_HOME"] == freshHome,
                "ProfileDesktopLaunch must set CODEX_HOME");

            // 16. Multi-account official ChatGPT login pool: JWT parse, auto-capture, switch, add-new, remove
            string poolHome = Path.Combine(tempDir, "official-pool");
            Directory.CreateDirectory(poolHome);
            Func<string, string, string, string> makeJwt = (em, acctId, planType) => {
                string headerB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"alg\":\"none\"}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                string payloadJson = "{\"email\":\"" + em + "\",\"https://api.openai.com/auth\":{\"chatgpt_account_id\":\"" + acctId + "\",\"chatgpt_plan_type\":\"" + planType + "\"}}";
                string payloadB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(payloadJson)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                return headerB64 + "." + payloadB64 + ".sig";
            };
            string authA = "{\"auth_mode\":\"chatgpt\",\"tokens\":{\"id_token\":\"" + makeJwt("alice@example.invalid", "acct-aaa-1111", "plus") + "\",\"access_token\":\"tok-a\"}}\n";
            string authB = "{\"auth_mode\":\"chatgpt\",\"tokens\":{\"id_token\":\"" + makeJwt("bob@example.invalid", "acct-bbb-2222", "pro") + "\",\"access_token\":\"tok-b\"}}\n";
            string proxyApikey = CodexDefaultProfile.RenderAuthJson("sk-proxy-synthetic");
            string dummyId, dummyLabel, dummyEmail, dummyPlan;
            Assert(!CodexDefaultProfile.TryParseOfficialAuth(Encoding.UTF8.GetBytes(proxyApikey), out dummyId, out dummyLabel, out dummyEmail, out dummyPlan),
                "TryParseOfficialAuth must reject apikey auth.json");

            File.WriteAllText(Path.Combine(poolHome, "auth.json"), authA, new UTF8Encoding(false));
            // Switch Official A -> Proxy (auto-archives A into official-accounts)
            CodexDefaultProfile.ApplyProxyConfigAndAuth(poolHome, "sk-cpa-pool-1",
                cfg => CodexDefaultProfile.Team(cfg, "gpt-5.4", "https://cpa.example.invalid/v1", false, Path.Combine(poolHome, "sub2-team.models.json")));
            var slotsAfterProxy = CodexDefaultProfile.ListOfficialAccounts(poolHome);
            Assert(slotsAfterProxy.Count == 1 && slotsAfterProxy[0].Label == "alice@example.invalid (Plus)",
                "Expected 1 archived official slot for Alice, got " + slotsAfterProxy.Count);
            string slotA = slotsAfterProxy[0].Id;

            // Prepare new official login (clears active auth.json, preserves Alice slot)
            CodexDefaultProfile.ApplyOfficialConfigAndAuth(poolHome, null, null, true);
            Assert(!File.Exists(Path.Combine(poolHome, "auth.json")), "prepareNewLogin should clear active auth.json");
            Assert(CodexDefaultProfile.ListOfficialAccounts(poolHome).Count == 1, "prepareNewLogin must preserve saved official slots");

            // Simulate user logging in as Official B
            File.WriteAllText(Path.Combine(poolHome, "auth.json"), authB, new UTF8Encoding(false));
            var slotsBoth = CodexDefaultProfile.ListOfficialAccounts(poolHome);
            Assert(slotsBoth.Count == 2, "Expected 2 saved official slots (Alice & Bob), got " + slotsBoth.Count);
            string slotB = slotsBoth.Find(s => s.Email == "bob@example.invalid").Id;
            Assert(slotsBoth.Find(s => s.Id == slotB).Label == "bob@example.invalid (Pro)", "Unexpected Bob label");

            // One-click switch from Official B -> Official A (without losing B)
            CodexDefaultProfile.ApplyOfficialConfigAndAuth(poolHome, null, slotA, false);
            Assert(File.ReadAllText(Path.Combine(poolHome, "auth.json")) == authA, "Switching to slotA did not restore exact Alice auth.json");
            Assert(CodexDefaultProfile.ListOfficialAccounts(poolHome).Count == 2, "Switching to slotA must preserve slotB");

            // Remove slotB
            Assert(CodexDefaultProfile.RemoveOfficialAccount(poolHome, slotB), "RemoveOfficialAccount failed for slotB");
            var slotsFinal = CodexDefaultProfile.ListOfficialAccounts(poolHome);
            Assert(slotsFinal.Count == 1 && slotsFinal[0].Id == slotA, "Expected only slotA remaining after removing slotB");

            // 17. Official models_cache.json enrichment preserves official metadata, visibility, and priority while excluding non-Codex CPA models
            string officialCache = "{\"models\":[" +
                "{\"slug\":\"gpt-6.3-astra\",\"display_name\":\"GPT-6.3-Astra\",\"description\":\"Our most capable and intuitive model.\",\"visibility\":\"list\",\"supported_in_api\":true,\"priority\":1,\"shell_type\":\"unified_exec\",\"default_reasoning_level\":\"low\",\"supported_reasoning_levels\":[{\"effort\":\"low\",\"description\":\"Fast\"},{\"effort\":\"persistent\",\"description\":\"Keep working\"}]}," +
                "{\"slug\":\"gpt-reserve\",\"display_name\":\"GPT-Reserve\",\"visibility\":\"hide\",\"supported_in_api\":true,\"priority\":2}," +
                "{\"slug\":\"gpt-5.6-terra\",\"display_name\":\"GPT-5.6-Terra\",\"visibility\":\"hide\",\"supported_in_api\":true,\"priority\":11}," +
                "{\"slug\":\"gpt-5.6-luna\",\"display_name\":\"GPT-5.6-Luna\",\"visibility\":\"list\",\"supported_in_api\":true,\"priority\":12}," +
                "{\"slug\":\"codex-auto-review\",\"display_name\":\"Codex Auto Review\",\"visibility\":\"hide\",\"supported_in_api\":true,\"priority\":13}" +
                "]}";
            File.WriteAllText(Path.Combine(tempDir, "models_cache.json"), officialCache, new UTF8Encoding(false));
            string cpaFullJson = "{\"object\":\"list\",\"data\":[" +
                "{\"id\":\"gpt-5.6-terra\",\"owned_by\":\"openai\"}," +
                "{\"id\":\"gpt-5.6-luna\",\"owned_by\":\"openai\"}," +
                "{\"id\":\"gpt-6-chat-thinking\",\"owned_by\":\"openai\"}," +
                "{\"id\":\"gpt-image-2\",\"owned_by\":\"openai\"}," +
                "{\"id\":\"gpt-6.3-astra\",\"owned_by\":\"openai\"}," +
                "{\"id\":\"gpt-oss-120b-medium\",\"owned_by\":\"openai\"}," +
                "{\"id\":\"codex-auto-review\",\"owned_by\":\"openai\"}," +
                "{\"id\":\"claude-sonnet-5-5-high\",\"owned_by\":\"anthropic\"}," +
                "{\"id\":\"gemini-4-argon-high\",\"owned_by\":\"google\"}," +
                "{\"id\":\"step-image-edit-2\",\"owned_by\":\"stepfun\"}" +
                "]}";
            string enrichedDefault = conn.RefreshAsync("sk-test-synthetic-0000000000000000", "0.180.0-alpha.5.1", new FakeCatalogHandler(cpaFullJson), CancellationToken.None)
                .GetAwaiter().GetResult();
            Assert(enrichedDefault == "gpt-6.3-astra", "Expected official priority #1 gpt-6.3-astra, got " + enrichedDefault);
            string enrichedCatalog = File.ReadAllText(Path.Combine(tempDir, "sub2-team.models.json"));
            Assert(enrichedCatalog.Contains("\"display_name\":\"GPT-6.3-Astra\"") &&
                   enrichedCatalog.Contains("\"shell_type\":\"unified_exec\"") &&
                   enrichedCatalog.Contains("\"effort\":\"persistent\"") &&
                   enrichedCatalog.Contains("\"Our most capable and intuitive model.\"") &&
                   enrichedCatalog.Contains("\"slug\":\"gpt-5.6-luna\"") &&
                   !enrichedCatalog.Contains("gpt-reserve") &&
                   !enrichedCatalog.Contains("claude-sonnet-5-5-high") &&
                   !enrichedCatalog.Contains("gemini-4-argon-high") &&
                   !enrichedCatalog.Contains("step-image-edit-2") &&
                   !enrichedCatalog.Contains("gpt-image-2") &&
                   !enrichedCatalog.Contains("gpt-6-chat-thinking") &&
                   !enrichedCatalog.Contains("gpt-oss-120b-medium"),
                "Enriched official catalog mismatch: " + enrichedCatalog);
            int idxAstra = enrichedCatalog.IndexOf("gpt-6.3-astra", StringComparison.Ordinal);
            int idxLuna = enrichedCatalog.IndexOf("gpt-5.6-luna", StringComparison.Ordinal);
            Assert(idxAstra >= 0 && idxLuna > idxAstra, "Expected gpt-6.3-astra before gpt-5.6-luna");
        } finally {
            try { Directory.Delete(tempDir, true); } catch { }
        }

        Console.WriteLine("PASS_MODEL_CATALOG_REGRESSION_TESTS (17/17)");
        return 0;
    }
}
