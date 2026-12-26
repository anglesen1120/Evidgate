using System.Net;
using System.Text.Json;
using Evidgate.Modules.Authoring.Trackers.Application;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace Hosts.IntegrationTests.SecretCanary;

/// <summary>
/// The tracker OAuth grant: consent start, the provider's redirect back with a code, and the token exchange
/// against a fake provider that hands back an access and a refresh token. Then disconnect.
/// </summary>
#pragma warning disable CA1001 // the fake is handed to the HTTP client factory, which owns and disposes it with the host
internal sealed class TrackerPlanter : CanaryPlanter
{
    private readonly string _access = "canary-access-" + Guid.NewGuid().ToString("N");
    private readonly string _refresh = "canary-refresh-" + Guid.NewGuid().ToString("N");
    private ProviderFake _provider = null!;

    internal override string Name => "tracker";

    internal override void Configure(CanaryHostSetup setup)
    {
        _provider = new ProviderFake(request => request.Body.Contains("canary-fail", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.BadGateway)
            : ProviderFake.Json(HttpStatusCode.OK, JsonSerializer.Serialize(new
            {
                access_token = _access,
                refresh_token = _refresh,
                scope = "read",
                expires_in = 3600,
                token_type = "Bearer",
            })));
        setup.Services.Add(services => services.Configure<HttpClientFactoryOptions>(
            nameof(ITrackerProviderClient),
            options => options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = _provider)));
    }

    internal override async Task PlantAsync(CanaryWorld world)
    {
        var admin = await world.TenantAdminAsync();
        world.Register(Canary.Of(CanaryClasses.TrackerTokens, "access", _access));
        world.Register(Canary.Of(CanaryClasses.TrackerTokens, "refresh", _refresh));
        var path = $"/v1/projects/{admin.ProjectId}/tracker-connections";

        var authorize = await world.SendAsync("tracker authorize", admin, HttpMethod.Post, path + "/linear/authorize", "{}");
        var url = authorize.Text("authorization_url") ?? throw new InvalidOperationException($"tracker authorize answered {(int)authorize.Status}: {authorize.Body}");
        var state = QueryHelpers.ParseQuery(new Uri(url).Query)["state"].ToString();
        authorize.Issues.Add(world.Register(Canary.Of(CanaryClasses.TrackerTokens, "oauth-state", state)).ToString());

        Action<HttpRequestMessage> browser = request => request.Headers.Remove("X-Evidgate-Org");
        var callback = "/v1/tracker-connections/linear/callback?state=" + Uri.EscapeDataString(state);
        await world.SendAsync("tracker callback", admin, HttpMethod.Get, callback + "&code=provider-code", null, browser);
        await world.SendAsync("tracker callback replayed", admin, HttpMethod.Get, callback + "&code=provider-code", null, browser);
        await world.SendAsync("tracker callback provider error", admin, HttpMethod.Get, callback + "&error=access_denied", null, browser);
        await world.SendAsync("tracker callback unknown state", admin, HttpMethod.Get,
            "/v1/tracker-connections/linear/callback?state=canary-unknown&code=provider-code", null, browser);

        var list = await world.SendAsync("tracker list", admin, HttpMethod.Get, path);
        await world.SendAsync("tracker disconnect unknown", admin, HttpMethod.Delete, $"{path}/{Guid.CreateVersion7()}");
        var connection = await world.QueryAsync("select id from public.tracker_connection limit 1");
        if (connection.Count == 0)
        {
            throw new InvalidOperationException($"no tracker_connection row after the callback; list answered {(int)list.Status}");
        }

        await world.SendAsync("tracker disconnect", admin, HttpMethod.Delete, $"{path}/{connection[0][0]}");

        // A second connection stays live to the end, so the scan sees live token ciphertext.
        var again = await world.SendAsync("tracker authorize (kept live)", admin, HttpMethod.Post, path + "/linear/authorize", "{}");
        var againUrl = again.Text("authorization_url") ?? throw new InvalidOperationException($"second authorize answered {(int)again.Status}: {again.Body}");
        var againState = QueryHelpers.ParseQuery(new Uri(againUrl).Query)["state"].ToString();
        again.Issues.Add(world.Register(Canary.Of(CanaryClasses.TrackerTokens, "oauth-state-kept", againState)).ToString());
        var kept = await world.SendAsync("tracker callback (kept live)", admin, HttpMethod.Get,
            "/v1/tracker-connections/linear/callback?state=" + Uri.EscapeDataString(againState) + "&code=provider-code", null, browser);
        if ((int)kept.Status >= 400)
        {
            throw new InvalidOperationException($"second tracker callback answered {(int)kept.Status}: {kept.Body}");
        }
    }

    internal override async Task ProveAsync(CanaryWorld world)
    {
        var secret = world.Environment.Covered["EVIDGATE__TRACKERS__LINEAR__CLIENTSECRET"].Value;
        var live = await world.CountAsync(
            "select count(*) from public.tracker_connection where access_token_cipher is not null and refresh_token_cipher is not null");
        var received = _provider.Received(secret);
        world.Ledger.Prove(CanaryClasses.TrackerTokens, live > 0 && received
            ? $"at scan time {live} tracker_connection row(s) hold access and refresh token ciphertext, and the provider fake received the client secret in the exchange"
            : $"NOT PLANTED: provider saw secret={received}, live connections with ciphertext={live}");
    }
}
