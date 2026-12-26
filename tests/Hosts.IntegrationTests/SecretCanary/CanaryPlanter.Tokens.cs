using System.Net;
using System.Text.Json;
using Evidgate.Modules.Policy.Webhooks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hosts.IntegrationTests.SecretCanary;

/// <summary>
/// The bearer secrets a project admin mints: the API token, the ingest token (create, rotate, CI exchange, revoke),
/// the report share token and the webhook signing secret. Each is read from the one response that returns it.
/// </summary>
internal sealed class ProjectTokensPlanter : CanaryPlanter
{
    private static readonly string[] ReadRun = ["run:read"];

    private const string Hook = "https://hooks.example.com/evidgate";

    internal override string Name => "project-tokens";

    internal override void Configure(CanaryHostSetup setup) =>
        setup.Services.Add(services =>
        {
            services.RemoveAll<IWebhookHostResolver>();
            services.AddSingleton<IWebhookHostResolver, PublicResolver>();
        });

    internal override async Task PlantAsync(CanaryWorld world)
    {
        var admin = await world.TenantAdminAsync();
        await PlantApiTokenAsync(world, admin);
        await PlantIngestTokenAsync(world, admin);
        await PlantWebhookAsync(world, admin);
        await PlantReportShareAsync(world, admin);
    }

    private static async Task PlantApiTokenAsync(CanaryWorld world, CanaryActor admin)
    {
        var expires = DateTimeOffset.UtcNow.AddDays(30).ToString("O");
        var body = JsonSerializer.Serialize(new { name = "canary-api", permissions = ReadRun, expires_at = expires });
        var create = await world.SendAsync("api token create", admin, HttpMethod.Post, $"/v1/projects/{admin.ProjectId}/api-tokens", body);
        var token = create.Text("token") ?? throw new InvalidOperationException($"api token create answered {(int)create.Status}: {create.Body}");
        world.IssuedWithHalf(create, CanaryClasses.ApiToken, "created", token);

        Action<HttpRequestMessage> bearer = request => { request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token); };
        await world.SendAsync("api token use", null, HttpMethod.Get, $"/v1/runs/{Guid.CreateVersion7()}", null, bearer);
        await world.SendAsync("api token wrong", null, HttpMethod.Get, $"/v1/runs/{Guid.CreateVersion7()}", null,
            request => { request.Headers.TryAddWithoutValidation("Authorization", "Bearer evg_wrong_" + Guid.NewGuid().ToString("N")); });
        await world.SendAsync("api token list", admin, HttpMethod.Get, $"/v1/projects/{admin.ProjectId}/api-tokens");
        var id = create.Text("id");
        await world.SendAsync("api token revoke", admin, HttpMethod.Delete, $"/v1/api-tokens/{id}");
        await world.SendAsync("api token use after revoke", null, HttpMethod.Get, $"/v1/runs/{Guid.CreateVersion7()}", null, bearer);
        world.Ledger.Prove(CanaryClasses.ApiToken, await world.CountAsync("select count(*) from public.api_token where revoked_at is not null") > 0
            ? "a revoked api_token row exists (the keyed digest of the plaintext the response returned once)"
            : "NOT PLANTED: no revoked api_token row");
    }

    private static async Task PlantIngestTokenAsync(CanaryWorld world, CanaryActor admin)
    {
        var path = $"/v1/projects/{admin.ProjectId}/ingest-tokens";
        var create = await world.SendAsync("ingest token create", admin, HttpMethod.Post, path, """{"name":"canary-ingest"}""");
        var secret = create.Text("secret") ?? throw new InvalidOperationException($"ingest token create answered {(int)create.Status}: {create.Body}");
        world.IssuedWithHalf(create, CanaryClasses.IngestToken, "created", secret);
        var id = create.Text("token", "id");

        var exchange = await world.SendAsync("ci exchange", null, HttpMethod.Post, "/v1/ci/token", JsonSerializer.Serialize(new { ingest_token = secret }));
        var jwt = exchange.Text("token") ?? throw new InvalidOperationException($"ci exchange answered {(int)exchange.Status}: {exchange.Body}");
        world.Issued(exchange, CanaryClasses.IngestToken, "ci-bearer", jwt);

        await world.SendAsync("ci exchange wrong", null, HttpMethod.Post, "/v1/ci/token",
            JsonSerializer.Serialize(new { ingest_token = "evg_ingest_" + Guid.NewGuid().ToString("N") }));

        var rotate = await world.SendAsync("ingest token rotate", admin, HttpMethod.Post, $"/v1/ingest-tokens/{id}/rotate");
        var rotated = rotate.Text("secret") ?? throw new InvalidOperationException($"ingest token rotate answered {(int)rotate.Status}: {rotate.Body}");
        world.IssuedWithHalf(rotate, CanaryClasses.IngestToken, "rotated", rotated);
        await world.SendAsync("ci exchange rotated", null, HttpMethod.Post, "/v1/ci/token", JsonSerializer.Serialize(new { ingest_token = rotated }));

        await world.SendAsync("ingest token list", admin, HttpMethod.Get, path);
        await world.SendAsync("ingest token revoke", admin, HttpMethod.Delete, $"/v1/ingest-tokens/{id}");
        await world.SendAsync("ci exchange revoked", null, HttpMethod.Post, "/v1/ci/token", JsonSerializer.Serialize(new { ingest_token = secret }));
        world.Ledger.Prove(CanaryClasses.IngestToken, await world.CountAsync("select count(*) from public.ingest_token") > 0
            ? "an ingest_token row exists (the keyed digest of the plaintext the response returned once)"
            : "NOT PLANTED: no ingest_token row");
    }

    private static async Task PlantWebhookAsync(CanaryWorld world, CanaryActor admin)
    {
        var path = $"/v1/projects/{admin.ProjectId}/webhook-endpoints";
        var create = await world.SendAsync("webhook create", admin, HttpMethod.Post, path, JsonSerializer.Serialize(new { url = Hook }));
        var secret = create.Text("secret") ?? throw new InvalidOperationException($"webhook create answered {(int)create.Status}: {create.Body}");
        world.IssuedWithHalf(create, CanaryClasses.WebhookSecret, "created", secret);
        var id = create.Text("id");

        await world.SendAsync("webhook list", admin, HttpMethod.Get, path);
        await world.SendAsync("webhook read", admin, HttpMethod.Get, $"{path}/{id}");
        await world.SendAsync("webhook update stale", admin, HttpMethod.Patch, $"{path}/{id}", """{"state":"disabled"}""", ifMatch: "\"99\"");
        await world.SendAsync("webhook update blocked url", admin, HttpMethod.Patch, $"{path}/{id}",
            """{"url":"http://169.254.169.254/latest"}""", ifMatch: create.ETag);
        await world.SendAsync("webhook read unknown", admin, HttpMethod.Get, $"{path}/{Guid.CreateVersion7()}");
        await world.SendAsync("webhook delete", admin, HttpMethod.Delete, $"{path}/{id}");
        world.Ledger.Prove(CanaryClasses.WebhookSecret, await world.CountAsync("select count(*) from public.webhook_endpoint where secret_ciphertext is not null") > 0
            ? "a webhook_endpoint row with secret_ciphertext exists (Data Protection ciphertext of the signing secret)"
            : "NOT PLANTED: no webhook_endpoint ciphertext row");
    }

    private static async Task PlantReportShareAsync(CanaryWorld world, CanaryActor admin)
    {
        var report = await world.SeedReportAsync(admin);
        var path = $"/v1/projects/{admin.ProjectId}/authoring/reports/{report}/shares";
        var create = await world.SendAsync("report share create", admin, HttpMethod.Post, path, """{"expires_in_days":7}""");
        var token = create.Text("token") ?? throw new InvalidOperationException($"report share create answered {(int)create.Status}: {create.Body}");
        world.IssuedWithHalf(create, CanaryClasses.ReportShare, "created", token);

        static Action<HttpRequestMessage> header(string value) => request => { request.Headers.TryAddWithoutValidation("X-Evidgate-Share-Token", value); };
        await world.SendAsync("report share read", null, HttpMethod.Get, "/v1/shared-report", null, header(token));
        await world.SendAsync("report share read wrong", null, HttpMethod.Get, "/v1/shared-report", null, header("evg_share_aaaaaaaaaaaa_" + Guid.NewGuid().ToString("N")));
        await world.SendAsync("report share list", admin, HttpMethod.Get, path);
        await world.SendAsync("report share revoke", admin, HttpMethod.Delete, $"{path}/{create.Text("id")}");
        await world.SendAsync("report share read revoked", null, HttpMethod.Get, "/v1/shared-report", null, header(token));
        world.Ledger.Prove(CanaryClasses.ReportShare, await world.CountAsync("select count(*) from public.test_report_share") > 0
            ? "a test_report_share row exists (prefix and keyed digest of the token the response returned once)"
            : "NOT PLANTED: no test_report_share row");
    }

    private sealed class PublicResolver : IWebhookHostResolver
    {
        public Task<System.Net.IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) =>
            Task.FromResult(new[] { IPAddress.Parse("93.184.216.34") });
    }
}
