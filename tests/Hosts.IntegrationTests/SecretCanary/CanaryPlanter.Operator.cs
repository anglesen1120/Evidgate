using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Identity.Login.Google;
using Evidgate.Modules.Notifications.Email;
using Microsoft.Extensions.DependencyInjection;

namespace Hosts.IntegrationTests.SecretCanary;

/// <summary>
/// The three secrets a platform operator types into the console: the AI provider key, the mail provider key and a
/// customer sign-in client secret. Each is published through <c>PUT /internal/operator/settings/{group}</c> with
/// the key check the real route runs, once with a key the fake provider accepts and once with one it refuses.
/// </summary>
#pragma warning disable CA1001 // the fakes are handed to the HTTP client factory, which owns and disposes them with the host
internal sealed class OperatorSettingsPlanter : CanaryPlanter
{
    private const string AiGroup = AiSettingsContract.Group;
    private const string AiSlot = AiSettingsContract.ProviderKey;
    private const string MailGroup = "mail.provider";
    private const string MailSlot = "api_key";
    private const string SignInGroup = "signin.google";
    private const string SignInSlot = "client_secret";
    private const string Small = "small-two";
    private const string Large = "large-two";

    private ProviderFake _ai = null!;
    private ProviderFake _mail = null!;
    private ProviderFake _signIn = null!;
    private string _good = string.Empty;
    private string _bad = string.Empty;

    internal override string Name => "operator-settings";

    internal override void Configure(CanaryHostSetup setup)
    {
        _good = "canary-accepted-" + Guid.NewGuid().ToString("N");
        _bad = "canary-refused-" + Guid.NewGuid().ToString("N");
        // The adapter presents the key in x-api-key (its default) and reads an event stream; usage in it is the acceptance.
        _ai = new ProviderFake(request => request.ApiKey == _good
            ? ProviderFake.Stream()
            : ProviderFake.Json(HttpStatusCode.Unauthorized, """{"type":"error","error":{"type":"authentication_error","message":"invalid key"}}"""));
        _mail = new ProviderFake(request => request.Bearer == _good
            ? request.Method == "GET"
                ? ProviderFake.Json(HttpStatusCode.OK, """{"data":[{"name":"evidgate.test","status":"verified"}],"has_more":false}""")
                : ProviderFake.Json(HttpStatusCode.OK, """{"id":"email-1"}""")
            : ProviderFake.Json(HttpStatusCode.Unauthorized, """{"message":"invalid key"}"""));
        _signIn = new ProviderFake(request => request.Body.Contains(_good, StringComparison.Ordinal)
            ? ProviderFake.Json(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""")
            : ProviderFake.Json(HttpStatusCode.Unauthorized, """{"error":"invalid_client"}"""));

        var values = setup.Configuration;
        values["EVIDGATE:Authoring:Generation:Routing:Catalog"] = PricedCatalog("small-one", "large-one", Small, Large);
        values["EVIDGATE:Authoring:Generation:Routing:CatalogVersion"] = "catalog-canary";
        values["EVIDGATE:Authoring:Generation:Routing:SmallModel"] = "small-one";
        values["EVIDGATE:Authoring:Generation:Routing:LargeModel"] = "large-one";
        values["EVIDGATE:Healing:Llm:Provider"] = "anthropic";
        values["EVIDGATE:Healing:Llm:BaseAddress"] = "https://provider.evidgate.test/v1/";
        values["EVIDGATE:Healing:Llm:ApiKeySecret"] = SecretNames.HealingLlmApiKey;
        values["EVIDGATE:Healing:Llm:GlobalDailyCapMicro"] = "900000000";
        values["EVIDGATE:Notifications:EmailEnabled"] = "true";
        values["EVIDGATE:Notifications:From"] = "Evidgate <no-reply@evidgate.test>";
        values["EVIDGATE:Notifications:AllowedSenderDomains"] = "evidgate.test";
        values["EVIDGATE:OIDC:GOOGLE:ClientId"] = "canary-deployed.apps.googleusercontent.com";
        values["EVIDGATE:OIDC:GOOGLE:HttpTimeoutSeconds"] = "10";

        setup.Services.Add(services =>
        {
            services.AddHttpClient(nameof(AnthropicMessagesProvider)).ConfigurePrimaryHttpMessageHandler(() => _ai);
            services.AddHttpClient(HealingLlmHttpClients.KeyCheck).ConfigurePrimaryHttpMessageHandler(() => _ai);
            services.AddHttpClient(ResendDomainProbe.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _mail);
            services.AddHttpClient(nameof(ResendEmailSender)).ConfigurePrimaryHttpMessageHandler(() => _mail);
            services.AddHttpClient(GoogleLoginHttpClients.TokenClient).ConfigurePrimaryHttpMessageHandler(() => _signIn);
        });
    }

    internal override async Task PlantAsync(CanaryWorld world)
    {
        var staff = await world.OperatorAsync();
        var ai = world.Register(Canary.Of(CanaryClasses.AiKey, "published", "canary-ai-" + Guid.NewGuid().ToString("N")));
        var aiBad = world.Register(Canary.Of(CanaryClasses.AiKey, "refused", "canary-ai-refused-" + Guid.NewGuid().ToString("N")));
        _good = ai.Value;
        await PublishAsync(world, staff, AiGroup, $$"""{"small_model":"{{Small}}","large_model":"{{Large}}"}""", AiSlot, ai.Value, aiBad.Value);
        world.Ledger.Prove(CanaryClasses.AiKey, _ai.Received(ai.Value)
            ? "the AI provider fake received the key check with the published value"
            : "NOT PLANTED: the AI provider fake never received the key");

        var mail = world.Register(Canary.Of(CanaryClasses.MailKey, "published", "canary-mail-" + Guid.NewGuid().ToString("N")));
        var mailBad = world.Register(Canary.Of(CanaryClasses.MailKey, "refused", "canary-mail-refused-" + Guid.NewGuid().ToString("N")));
        _good = mail.Value;
        await PublishAsync(world, staff, MailGroup, """{"provider":"resend","sender":"Evidgate <no-reply@evidgate.test>"}""", MailSlot, mail.Value, mailBad.Value);
        world.Ledger.Prove(CanaryClasses.MailKey, _mail.Received(mail.Value)
            ? "the mail provider fake received the domain check with the published value"
            : "NOT PLANTED: the mail provider fake never received the key");

        var signIn = world.Register(Canary.Of(CanaryClasses.SignInSecret, "published", "canary-signin-" + Guid.NewGuid().ToString("N")));
        var signInBad = world.Register(Canary.Of(CanaryClasses.SignInSecret, "refused", "canary-signin-refused-" + Guid.NewGuid().ToString("N")));
        _good = signIn.Value;
        var clientId = $"canary-{Guid.NewGuid():N}.apps.googleusercontent.com";
        await PublishAsync(world, staff, SignInGroup, $$"""{"client_id":"{{clientId}}"}""", SignInSlot, signIn.Value, signInBad.Value);
        world.Ledger.Prove(CanaryClasses.SignInSecret, _signIn.Received(signIn.Value)
            ? "the sign-in token endpoint fake received the check with the published value"
            : "NOT PLANTED: the sign-in token endpoint fake never received the secret");

        await PlantHostedWorkerAsync(world, staff);
        world.Ledger.Prove(CanaryClasses.OperatorSession, "the operator route answered with the real session store's cookie");
        world.Register(Canary.Of(CanaryClasses.OperatorSession, "cookie", staff.SessionCookieValue));
    }

    private static async Task PublishAsync(
        CanaryWorld world, CanaryActor staff, string group, string fields, string slot, string good, string bad)
    {
        var path = "/internal/operator/settings/" + group;
        var view = await world.SendAsync(group + " view", staff, HttpMethod.Get, path, client: world.OperatorClient);
        var etag = view.ETag ?? throw new InvalidOperationException($"{group} view answered {view.Status} without a tag: {view.Body}");

        // A refused key check first: the answer, the log and the audit trail of a failed publish are part of the scan.
        var refused = await world.SendAsync(
            group + " publish refused", staff, HttpMethod.Put, path, Json(fields, slot, bad), ifMatch: etag, client: world.OperatorClient);
        var staleTag = "\"" + Guid.NewGuid() + "\"";
        await world.SendAsync(
            group + " publish stale", staff, HttpMethod.Put, path, Json(fields, slot, good), ifMatch: staleTag, client: world.OperatorClient);
        var published = await world.SendAsync(
            group + " publish", staff, HttpMethod.Put, path, Json(fields, slot, good), ifMatch: etag, client: world.OperatorClient);
        if (!published.Is(HttpStatusCode.OK))
        {
            throw new InvalidOperationException($"{group} publish answered {(int)published.Status}: {published.Body} (refused answered {(int)refused.Status})");
        }

        await world.SendAsync(group + " view after", staff, HttpMethod.Get, path, client: world.OperatorClient);
        await world.SendAsync(group + " history", staff, HttpMethod.Get, path + "/history?limit=50", client: world.OperatorClient);
    }

    private static async Task PlantHostedWorkerAsync(CanaryWorld world, CanaryActor staff)
    {
        var create = await world.SendAsync(
            "hosted worker create", staff, HttpMethod.Post, "/internal/operator/hosted-workers", """{"name":"canary-worker","valid_hours":24}""", client: world.OperatorClient);
        var pem = create.Text("private_key");
        if (!create.Is(HttpStatusCode.OK) || pem is null || create.Text("id") is not { } id)
        {
            CanaryClasses.Unreachable[CanaryClasses.HostedWorker] = $"the operator create route answered {(int)create.Status}: {create.ErrorCode()}";
            return;
        }

        world.Issued(create, CanaryClasses.HostedWorker, "private-key", pem);
        world.Ledger.Register(Canary.Pem(CanaryClasses.HostedWorker, "private-key-lines", pem));
        create.Issues.Add(CanaryClasses.HostedWorker + "/private-key-lines");
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(pem);
        var assertion = CanaryAssertions.Sign(ecdsa, Guid.Parse(id), "urn:evidgate:hosted-workers:token");
        var exchange = await world.SendAsync(
            "hosted worker exchange", null, HttpMethod.Post, "/v1/hosted-workers/token", JsonSerializer.Serialize(new { assertion }));
        await world.SendAsync(
            "hosted worker exchange wrong audience", null, HttpMethod.Post, "/v1/hosted-workers/token",
            JsonSerializer.Serialize(new { assertion = CanaryAssertions.Sign(ecdsa, Guid.Parse(id), "urn:evidgate:agents:token") }));
        var token = exchange.Text("token") ?? throw new InvalidOperationException($"hosted worker exchange answered {(int)exchange.Status}: {exchange.ErrorCode()}");
        world.Issued(exchange, CanaryClasses.HostedWorker, "worker-token", token);
        await world.SendAsync(
            "hosted worker claim", null, HttpMethod.Post, "/v1/hosted-workers/jobs/claim", null,
            request =>
            {
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                request.Headers.TryAddWithoutValidation("Idempotency-Key", Guid.CreateVersion7().ToString("N"));
            });
        world.Ledger.Prove(CanaryClasses.HostedWorker, "the worker exchanged a signed assertion for a token and presented it to the claim route");

        await world.SendAsync(
            "hosted worker revoke", staff, HttpMethod.Post, $"/internal/operator/hosted-workers/{id}/revoke", client: world.OperatorClient);
    }

    // The key check and the generation call both resolve the model here, so every configured model needs a price.
    private static string PricedCatalog(params string[] models) =>
        "[" + string.Join(",", models.Select(model => $$"""
            {"model":"{{model}}","inputUsdPerMTok":2,"outputUsdPerMTok":10,"cacheReadUsdPerMTok":0.5,"cacheWriteUsdPerMTok":3,"maxOutputTokens":1000,"structuredOutput":false,"priceDate":"2026-01-02","priceSource":"https://prices.example/"}
            """)) + "]";

    private static string Json(string fields, string slot, string secret) =>
        "{\"fields\":" + fields + ",\"secrets\":{" + JsonSerializer.Serialize(slot) + ":" + JsonSerializer.Serialize(secret) + "}}";
}

/// <summary>Signs the ES256 assertion an agent or hosted worker exchanges for a token.</summary>
internal static class CanaryAssertions
{
    internal static string Sign(ECDsa key, Guid identity, string audience)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object> { ["alg"] = "ES256", ["typ"] = "JWT" }));
        var claims = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["iss"] = identity.ToString("D"),
            ["sub"] = identity.ToString("D"),
            ["aud"] = audience,
            ["jti"] = Guid.CreateVersion7().ToString("D"),
            ["iat"] = now,
            ["exp"] = now + 60,
        }));
        var input = header + "." + claims;
        var signature = key.SignData(System.Text.Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

        return input + "." + Base64Url(signature);
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
