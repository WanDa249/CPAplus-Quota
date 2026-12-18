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
    }

    public static void Main()
    {
        try { Run().GetAwaiter().GetResult(); } catch (Exception error) { Console.Error.WriteLine(error.Message); Environment.ExitCode = 1; }
    }
}
