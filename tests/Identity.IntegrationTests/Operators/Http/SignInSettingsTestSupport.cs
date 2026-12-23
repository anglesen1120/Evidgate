using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Identity.Login;
using Evidgate.Modules.Identity.Login.Entra;
using Evidgate.Modules.Identity.Login.Google;
using Evidgate.Modules.Identity.Login.Settings;
using Evidgate.Testing;
using Identity.IntegrationTests.Login.Completion;
using Identity.IntegrationTests.Login.Entra;
using Identity.IntegrationTests.Login.Google;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>One customer sign-in provider: its settings group, deployment pair and OIDC configuration keys.</summary>
internal sealed record SignInProvider(
    string Name,
    string Group,
    string DeployedClientId,
    string DeployedClientSecret,
    string ClientIdConfigKey,
    string ClientSecretConfigKey,
    string HttpTimeoutConfigKey,
    string DefaultSubject)
{
    internal static SignInProvider Google { get; } = new(
        GoogleLoginProvider.ProviderName,
        SignInSettings.GoogleGroup,
        GoogleTestHarness.ClientId,
        GoogleTestHarness.ClientSecret,
        "EVIDGATE:OIDC:GOOGLE:ClientId",
        SecretNames.ToConfigurationKey(SecretNames.OidcGoogleClientSecret),
        "EVIDGATE:OIDC:GOOGLE:HttpTimeoutSeconds",
        "signin-settings-subject-1");

    internal static SignInProvider Entra { get; } = new(
        EntraLoginProvider.ProviderName,
        SignInSettings.EntraGroup,
        FakeEntraIdp.ClientId,
        FakeEntraIdp.ClientSecret,
        "EVIDGATE:OIDC:ENTRA:ClientId",
        SecretNames.ToConfigurationKey(SecretNames.OidcEntraClientSecret),
        "EVIDGATE:OIDC:ENTRA:HttpTimeoutSeconds",
        FakeEntraIdp.SubjectOf(FakeEntraIdp.TenantId, FakeEntraIdp.ObjectId));

    internal static IReadOnlyList<SignInProvider> All { get; } = [Google, Entra];

    internal static SignInProvider Named(string name) => name == GoogleLoginProvider.ProviderName ? Google : Entra;

    /// <summary>A policy-valid client id this provider has never seen; distinct from the deployment id.</summary>
    internal string NewClientId(string label) => this == Google
        ? $"evidgate-{label}-{Guid.CreateVersion7():N}.apps.googleusercontent.com"
        : Guid.CreateVersion7().ToString("D");

    /// <summary>A synthetic secret marker, unique per call so a scan cannot match a neighbour's value.</summary>
    internal static string NewSecret(string label) =>
        "evidgate-synthetic-signin-secret-" + label + "-" + Guid.CreateVersion7().ToString("N");
}

/// <summary>One token-endpoint call as the fake provider saw it.</summary>
internal sealed record SignInTokenCall(string ClientId, string Secret, string Code, string CodeVerifier);

/// <summary>
/// The fake token endpoint both customer providers call: accepts only a registered pair, answers a random
/// check code with <c>invalid_grant</c> and any other code with the issued ID token, records every call, and
/// lets a case hook a call before the standard answer.
/// </summary>
internal sealed class SignInTokenEndpoint
{
    private readonly ConcurrentDictionary<string, string> _accepted = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _issued = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<SignInTokenCall> _calls = new();

    internal ConcurrentQueue<SignInTokenCall> Calls => _calls;

    /// <summary>Answers a call early; returning null falls through to the standard answer.</summary>
    internal Func<SignInTokenCall, CancellationToken, Task<HttpResponseMessage?>>? Override { get; set; }

    internal void Accept(string clientId, string secret) => _accepted[clientId] = secret;

    internal void Issue(string code, string idToken) => _issued[code] = idToken;

    internal SignInTokenCall[] CallsFor(string code) => [.. _calls.Where(call => call.Code == code)];

    internal HttpMessageHandler CreateHandler() => new GoogleTestHttpHandler(HandleAsync);

    private async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
        var call = new SignInTokenCall(
            form["client_id"].ToString(),
            form["client_secret"].ToString(),
            form["code"].ToString(),
            form["code_verifier"].ToString());
        _calls.Enqueue(call);

        if (Override is { } responder && await responder(call, cancellationToken) is { } answer)
        {
            return answer;
        }

        if (!(_accepted.TryGetValue(call.ClientId, out var expected)
              && string.Equals(expected, call.Secret, StringComparison.Ordinal)))
        {
            return GoogleTestHttpHandler.Json("""{"error":"invalid_client"}""", HttpStatusCode.Unauthorized);
        }

        return _issued.TryGetValue(call.Code, out var token)
            ? GoogleTestHttpHandler.Json(OperatorHttpTestHost.TokenBody(token))
            : GoogleTestHttpHandler.Json("""{"error":"invalid_grant"}""", HttpStatusCode.BadRequest);
    }
}

internal sealed record SignInStart(
    HttpStatusCode Status, string? ErrorCode, Uri? Location, LoginStatePayload? Pending, string? CookieValue)
{
    internal string? ClientId => Location is null
        ? null
        : QueryHelpers.ParseQuery(Location.Query)["client_id"].ToString();
}

internal sealed record SignInAnswer(
    HttpStatusCode Status, string? ErrorCode, string Body, string? SessionCookie, SignInTokenCall? Exchange);

internal sealed record SignInLogin(SignInStart Start, SignInAnswer Answer);

internal sealed record SignInEnrollment(string Subject, Guid UserId, Guid OrgId);

/// <summary>
/// A test's two customer providers over the real host and database: the deployment pair in configuration,
/// the fake token endpoint behind both providers and the fake Entra JWKS. Also owns the public clients.
/// </summary>
internal sealed class SignInRig : IAsyncDisposable
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private readonly SettingsWorld _world;
    private readonly FakeEntraIdp _entra;
    private readonly FakeEntraHandler _entraJwks;
    private readonly Dictionary<OperatorHttpTestHost, HttpClient> _clients = [];

    internal SignInRig(SettingsWorld world)
    {
        _world = world;
        _entra = new FakeEntraIdp(now: DateTimeOffset.UtcNow);
        _entraJwks = new FakeEntraHandler((_, _) => Task.FromResult(FakeEntraHandler.Json(_entra.JwksJson())));
        Endpoint.Accept(SignInProvider.Google.DeployedClientId, SignInProvider.Google.DeployedClientSecret);
        Endpoint.Accept(SignInProvider.Entra.DeployedClientId, SignInProvider.Entra.DeployedClientSecret);
    }

    internal SettingsWorld World => _world;

    internal SignInTokenEndpoint Endpoint { get; } = new();

    internal OperatorHttpTestHost NewHost(
        bool listen = true,
        TimeSpan? poll = null,
        CapturingLoggerProvider? logs = null,
        bool deployed = true,
        Dictionary<string, string?>? extra = null) =>
        _world.NewHost(new SettingsHostConfig
        {
            Listen = listen,
            PollInterval = poll,
            Logs = logs,
            Extra = BuildExtra(deployed, extra),
            Services = services =>
            {
                services.AddHttpClient(GoogleLoginHttpClients.TokenClient)
                    .ConfigurePrimaryHttpMessageHandler(Endpoint.CreateHandler);
                services.AddHttpClient(EntraLoginHttpClients.TokenClient)
                    .ConfigurePrimaryHttpMessageHandler(Endpoint.CreateHandler);
                services.AddHttpClient(EntraLoginHttpClients.JwksClient)
                    .ConfigurePrimaryHttpMessageHandler(() => _entraJwks);
            },
        });

    internal HttpClient CustomerClient(OperatorHttpTestHost host)
    {
        if (!_clients.TryGetValue(host, out var client))
        {
            client = host.CreateTenantClient();
            _clients[host] = client;
        }

        return client;
    }

    internal async Task<SignInStart> StartAsync(OperatorHttpTestHost host, SignInProvider provider)
    {
        using var response = await CustomerClient(host).SendAsync(
            LoginCompletionTestHost.StartRequest(provider.Name), Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        if (response.StatusCode != HttpStatusCode.Found)
        {
            return new SignInStart(response.StatusCode, ErrorCodeOf(body), null, null, null);
        }

        var (payload, cookie) = LoginCompletionTestHost.PendingLogin(host.Services, response);
        return new SignInStart(response.StatusCode, null, response.Headers.Location, payload, cookie);
    }

    internal async Task<SignInAnswer> CompleteAsync(
        OperatorHttpTestHost host,
        SignInProvider provider,
        SignInStart started,
        Action<GoogleTokenSigning, Dictionary<string, object>>? google = null,
        Action<EntraTokenSpec>? entra = null,
        Action<Dictionary<string, object>>? entraClaims = null)
    {
        started.Pending.ShouldNotBeNull("the start must have written a pending-login cookie");
        var pending = started.Pending!;
        var code = "code-" + Guid.CreateVersion7().ToString("N");
        Endpoint.Issue(code, Mint(host, provider, pending, google, entra, entraClaims));
        using var request = LoginCompletionTestHost.CallbackRequest(
            provider.Name, started.CookieValue, pending.State, code);
        using var response = await CustomerClient(host).SendAsync(request, Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        var exchange = Endpoint.CallsFor(code).LastOrDefault();
        return new SignInAnswer(
            response.StatusCode,
            ErrorCodeOf(body),
            body,
            LoginCompletionTestHost.SessionCookieValue(response),
            exchange);
    }

    internal async Task<SignInLogin> LoginAsync(
        OperatorHttpTestHost host,
        SignInProvider provider,
        Action<GoogleTokenSigning, Dictionary<string, object>>? google = null,
        Action<EntraTokenSpec>? entra = null,
        Action<Dictionary<string, object>>? entraClaims = null)
    {
        var start = await StartAsync(host, provider);
        start.Status.ShouldBe(HttpStatusCode.Found, $"{provider.Name} start");
        start.ClientId.ShouldNotBeNullOrEmpty();
        var answer = await CompleteAsync(host, provider, start, google, entra, entraClaims);
        return new SignInLogin(start, answer);
    }

    /// <summary>The first sign-in creates the user row and is refused; then the member is seeded and admitted.</summary>
    internal async Task<SignInEnrollment> EnrollAsync(OperatorHttpTestHost host, SignInProvider provider)
    {
        var first = await LoginAsync(host, provider);
        first.Answer.Status.ShouldBe(
            HttpStatusCode.Forbidden, "a verified identity without a membership is refused and creates its user row");
        first.Answer.SessionCookie.ShouldBeNull();
        var userId = await LoginCompletionTestHost.UserIdAsync(_world.Database, provider.Name, provider.DefaultSubject);
        var orgId = await _world.Database.SeedOrgAsync(cancellationToken: Token);
        if (provider == SignInProvider.Entra)
        {
            await _world.Database.SeedAsync(
                "update public.organization set allowed_entra_tenant_ids = @tenants::uuid[] where id = @id",
                [("tenants", new[] { FakeEntraIdp.TenantId }), ("id", orgId)],
                Token);
        }

        await LoginCompletionTestHost.SeedMembershipAsync(_world.Database, orgId, userId);
        return new SignInEnrollment(provider.DefaultSubject, userId, orgId);
    }

    internal Task<long> SessionCountAsync() =>
        SettingsDb.ScalarAsync<long>(_world.Database, "select count(*) from public.session");

    internal static async Task<string[]> ProvidersAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/v1/auth/providers", Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(Token);
        return [.. json.GetProperty("providers").EnumerateArray().Select(item => item.GetString()!)];
    }

    internal static string? ErrorCodeOf(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        using var document = JsonDocument.Parse(body);
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("error", out var error)
            && error.TryGetProperty("code", out var code)
            ? code.GetString()
            : null;
    }

    public ValueTask DisposeAsync()
    {
        foreach (var client in _clients.Values)
        {
            client.Dispose();
        }

        _clients.Clear();
        return ValueTask.CompletedTask;
    }

    private string Mint(
        OperatorHttpTestHost host,
        SignInProvider provider,
        LoginStatePayload pending,
        Action<GoogleTokenSigning, Dictionary<string, object>>? google,
        Action<EntraTokenSpec>? entra,
        Action<Dictionary<string, object>>? entraClaims)
    {
        var audience = pending.ClientId ?? provider.DeployedClientId;
        if (provider == SignInProvider.Google)
        {
            return host.Tokens.Mint((signing, claims) =>
            {
                signing.KeyId = host.Keys.KeyId;
                signing.Audience = audience;
                claims["nonce"] = pending.Nonce;
                claims["sub"] = provider.DefaultSubject;
                claims["email"] = "signin-member@evidgate.test";
                claims["email_verified"] = true;
                claims["name"] = "Sign-in Member";
                google?.Invoke(signing, claims);
            });
        }

        return _entra.Mint(
            spec =>
            {
                spec.Audience = audience;
                entra?.Invoke(spec);
            },
            claims =>
            {
                claims["nonce"] = pending.Nonce;
                entraClaims?.Invoke(claims);
            });
    }

    private static Dictionary<string, string?> BuildExtra(
        bool deployed, Dictionary<string, string?>? extra)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (extra is not null)
        {
            foreach (var pair in extra)
            {
                values[pair.Key] = pair.Value;
            }
        }

        if (deployed)
        {
            AddPair(values, SignInProvider.Google);
            AddPair(values, SignInProvider.Entra);
        }

        return values;
    }

    private static void AddPair(Dictionary<string, string?> values, SignInProvider provider)
    {
        values.TryAdd(provider.ClientIdConfigKey, provider.DeployedClientId);
        values.TryAdd(provider.ClientSecretConfigKey, provider.DeployedClientSecret);
    }
}
