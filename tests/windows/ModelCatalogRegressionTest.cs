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
        } finally {
            try { Directory.Delete(tempDir, true); } catch { }
        }

        Console.WriteLine("PASS_MODEL_CATALOG_REGRESSION_TESTS (6/6)");
        return 0;
    }
}
