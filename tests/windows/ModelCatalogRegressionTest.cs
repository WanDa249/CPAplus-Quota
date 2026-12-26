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

        // 2. CodexDefaultProfile.Team must emit model_catalog_json and omit model_catalog_url
        string catalogPath = @"C:\Users\test\.codex\sub2-team.models.json";
        string helperPath = @"C:\Users\test\AppData\Local\CPAplusQuota\Codex\SwitchboxCredential-0.1.50.0.exe";
        bool remote = CodexConnection.SupportsRemoteCatalog("0.177.4");
        string teamToml = CodexDefaultProfile.Team(
            "model_provider = \"openai\"\nmodel = \"old\"\n",
            "gpt-5.4",
            "https://sub2.ecanda.top/v1",
            remote,
            catalogPath,
            helperPath
        );
        Assert(teamToml.Contains("model_catalog_json = \"C:\\\\Users\\\\test\\\\.codex\\\\sub2-team.models.json\""),
            "Team config missing model_catalog_json:\n" + teamToml);
        Assert(!teamToml.Contains("model_catalog_url"), "Team config must NOT contain model_catalog_url:\n" + teamToml);
        Assert(!teamToml.Contains("\\/"), "Team config must NOT contain TOML-invalid escaped slashes:\n" + teamToml);
        Assert(teamToml.Contains("requires_openai_auth = false"), "Team config missing requires_openai_auth = false");

        // 3. CodexDefaultProfile.Official cleanly strips model_catalog_json
        string officialToml = CodexDefaultProfile.Official(teamToml);
        Assert(!officialToml.Contains("model_catalog_json"), "Official config should strip model_catalog_json:\n" + officialToml);
        Assert(!officialToml.Contains("sub2-team"), "Official config should strip sub2-team provider:\n" + officialToml);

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

            // 8. Official() and Team() strip stale cli_auth_credentials_store
            string staleToml = "model = \"old\"\ncli_auth_credentials_store = \"ephemeral\"\n";
            string officialClean = CodexDefaultProfile.Official(staleToml);
            Assert(!officialClean.Contains("cli_auth_credentials_store"), "Official() must strip stale cli_auth_credentials_store:\n" + officialClean);
            string teamClean = CodexDefaultProfile.Team(staleToml, "gpt-5.4", "https://sub2.ecanda.top/v1", false, catalogPath, helperPath);
            Assert(!teamClean.Contains("cli_auth_credentials_store"), "Team() must strip stale cli_auth_credentials_store:\n" + teamClean);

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
            // 11. OpenAI /v1/models { data: [{ id }] } synthesizes a Codex-compatible catalog and prioritizes GPT-5/Codex
            string openAiJson = "{\"object\":\"list\",\"data\":[{\"id\":\"claude-sonnet-4\"},{\"id\":\"gpt-5.4\"},{\"id\":\"gpt-5.3-codex\"},{\"id\":\"gpt-5.4\"},{\"id\":\"bad model\"}]}";
            string openAiChosen = conn.RefreshAsync("sk-test-synthetic-0000000000000000", "0.177.4", new FakeCatalogHandler(openAiJson), CancellationToken.None)
                .GetAwaiter().GetResult();
            Assert(openAiChosen == "gpt-5.4", "Expected gpt-5.4 from OpenAI data list, got " + openAiChosen);
            string openAiCatalog = File.ReadAllText(Path.Combine(tempDir, "sub2-team.models.json"));
            Assert(openAiCatalog.Contains("\"models\"") && openAiCatalog.Contains("\"slug\":\"gpt-5.4\"") && openAiCatalog.Contains("\"slug\":\"gpt-5.3-codex\"") &&
                   openAiCatalog.Contains("\"shell_type\":\"shell_command\"") && openAiCatalog.Contains("\"truncation_policy\"") &&
                   !openAiCatalog.Contains("bad model"),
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
        } finally {
            try { Directory.Delete(tempDir, true); } catch { }
        }

        Console.WriteLine("PASS_MODEL_CATALOG_REGRESSION_TESTS (12/12)");
        return 0;
    }
}
