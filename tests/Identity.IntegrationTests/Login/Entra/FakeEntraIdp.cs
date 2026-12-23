using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Identity.Login;
using Evidgate.Modules.Identity.Login.Entra;
using Evidgate.Modules.Identity.Login.Settings;
using Identity.IntegrationTests.Login.Google;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Identity.IntegrationTests.Login.Entra;

/// <summary>
/// A Microsoft Entra ID stand-in the test owns: signing keys that publish a per-key <c>issuer</c>, a token
/// endpoint that answers an ID token minted for the tenant and object a test names, and a keys endpoint.
/// No socket is ever opened and no test calls Microsoft.
/// </summary>
/// <remarks>
/// <para>
/// Driving it: <c>new FakeEntraIdp()</c> pins the clock to a fixed instant (pass <c>DateTimeOffset.UtcNow</c> when
/// the code under test reads the wall clock, as a host does). <see cref="Provider"/> is the real
/// <see cref="EntraLoginProvider"/> with its token and keys calls answered by <see cref="TokenHandler"/> and
/// <see cref="JwksHandler"/>; <see cref="Mint"/> builds an ID token and its two knobs break exactly one thing
/// (an <see cref="EntraTokenSpec"/> property or a raw claim); <see cref="IdTokenOverride"/> replaces what the token
/// endpoint returns; <see cref="Keys"/> is what the keys endpoint publishes. <see cref="LoginProvider"/> is the
/// same provider as an <see cref="ILoginProvider"/> whose nonce follows the <c>start</c> route, so a whole host
/// sign-in (start, then callback) verifies against the nonce the route generated.
/// </para>
/// <para>
/// <see cref="Compose"/> builds the shipping composition (<c>AddEntraLogin</c>: the options validators, the secret
/// post-configure, the outbound allow-list and the no-redirect clients) with only the primary HTTP handlers
/// replaced, for tests that must prove the deployment wiring rather than the provider alone.
/// </para>
/// </remarks>
internal sealed class FakeEntraIdp
{
    internal const string ClientId = "9f1d2b7e-0c4a-4e0b-8a55-3d2a1f6c7b90";
    internal const string ClientSecret = "entra-test-client-secret-value";
    internal const string DefaultNonce = "entra-test-nonce-1";
    internal const string Email = "member@contoso.test";
    internal const string DisplayName = "Entra Test Member";

    internal static readonly Guid TenantId = new("c1d2e3f4-0a1b-4c2d-9e3f-4a5b6c7d8e9f");
    internal static readonly Guid OtherTenantId = new("a7b6c5d4-3e2f-4a1b-8c9d-0e1f2a3b4c5d");
    internal static readonly Guid ObjectId = new("0b1c2d3e-4f5a-4b6c-8d7e-9f0a1b2c3d4e");
    internal static readonly Uri RedirectUri = new("https://app.evidgate.test/v1/auth/oidc/entra/callback", UriKind.Absolute);

    internal static readonly DateTimeOffset FixedNow = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private readonly ILoggerFactory _loggers;

    internal FakeEntraIdp(DateTimeOffset? now = null, EntraLoginOptions? options = null, ILoggerFactory? loggers = null)
    {
        Settings = options ?? Options();
        Clock = new MutableTimeProvider(now ?? FixedNow);
        _loggers = loggers ?? NullLoggerFactory.Instance;
        Keys.Add(new FakeEntraKey());

        TokenHandler = new FakeEntraHandler((_, _) => Task.FromResult(
            FakeEntraHandler.Json(TokenResponse(IdTokenOverride?.Invoke() ?? Mint()))));
        JwksHandler = new FakeEntraHandler((_, _) => Task.FromResult(FakeEntraHandler.Json(JwksJson())));

        var wrapped = Microsoft.Extensions.Options.Options.Create(Settings);
        var cache = new HttpEntraJwksCache(new HttpClient(JwksHandler), wrapped, Clock, _loggers.CreateLogger<HttpEntraJwksCache>());
        Validator = new EntraIdTokenValidator(cache, wrapped, Clock);
        Provider = new EntraLoginProvider(new HttpClient(TokenHandler), Validator, wrapped, _loggers.CreateLogger<EntraLoginProvider>());
        LoginProvider = new NonceFollowingProvider(Provider, this);
    }

    internal EntraLoginOptions Settings { get; }

    internal MutableTimeProvider Clock { get; }

    /// <summary>What the keys endpoint publishes; the first entry signs the default token.</summary>
    internal List<FakeEntraKey> Keys { get; } = [];

    internal FakeEntraKey Key => Keys[0];

    internal FakeEntraHandler TokenHandler { get; }

    internal FakeEntraHandler JwksHandler { get; }

    internal EntraIdTokenValidator Validator { get; }

    internal EntraLoginProvider Provider { get; }

    /// <summary>The provider as the routes see it; <c>BuildAuthorizationUrl</c> records the nonce the tokens then carry.</summary>
    internal ILoginProvider LoginProvider { get; }

    /// <summary>The nonce a default token carries; the provider under test is asked to expect this one.</summary>
    internal string ExpectedNonce { get; set; } = DefaultNonce;

    /// <summary>Replaces the ID token the default token endpoint returns.</summary>
    internal Func<string>? IdTokenOverride { get; set; }

    internal static EntraLoginOptions Options(string? clientId = ClientId, string? clientSecret = ClientSecret, int clockSkewSeconds = 60) => new()
    {
        ClientId = clientId,
        ClientSecret = clientSecret,
        ClockSkewSeconds = clockSkewSeconds,
    };

    internal static string SubjectOf(Guid tenantId, Guid objectId) => $"{tenantId:D}:{objectId:D}";

    internal static string TokenResponse(string idToken) =>
        $$"""{"access_token":"ignored","token_type":"Bearer","expires_in":3599,"id_token":"{{idToken}}"}""";

    internal LoginCallbackRequest Callback(string code = "test-authorization-code") => new(
        Code: code,
        CodeVerifier: "test-code-verifier-0123456789abcdef",
        Nonce: ExpectedNonce,
        RedirectUri: RedirectUri,
        Client: new LoginClient(ClientId, ClientSecret, SecretVersion: null));

    /// <summary>
    /// A complete Entra ID token signed by <see cref="Key"/>: <paramref name="spec"/> sets the tenant, object,
    /// audience, issuer, lifetime and signing; <paramref name="claims"/> then edits the raw claim bag (a missing
    /// or mistyped claim). The claim bag also carries <c>sub</c>, <c>upn</c>, <c>preferred_username</c> and
    /// <c>unique_name</c> with values no sign-in may ever use as an identity.
    /// </summary>
    internal string Mint(Action<EntraTokenSpec>? spec = null, Action<Dictionary<string, object>>? claims = null)
    {
        var token = new EntraTokenSpec(Key);
        spec?.Invoke(token);

        var bag = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["nonce"] = ExpectedNonce,
            ["tid"] = token.TenantId.ToString("D"),
            ["oid"] = token.ObjectId.ToString("D"),
            ["sub"] = "pairwise-sub-never-an-identity",
            ["upn"] = "upn-never-an-identity@contoso.test",
            ["preferred_username"] = "preferred-never-an-identity@contoso.test",
            ["unique_name"] = "unique-never-an-identity@contoso.test",
            ["email"] = Email,
            ["xms_edov"] = true,
            ["name"] = DisplayName,
        };
        claims?.Invoke(bag);

        return token.Unsigned ? Unsigned(bag) : Sign(token, bag);
    }

    /// <summary>The shipping composition with only the two primary HTTP handlers replaced by this IdP.</summary>
    /// <param name="settings">Extra configuration under <c>EVIDGATE:OIDC:ENTRA</c> (by property name).</param>
    /// <param name="secret">The client secret the secret provider answers, or null for none.</param>
    /// <param name="loggers">A logger provider to capture the composition's log lines, or null.</param>
    internal ServiceProvider Compose(
        IReadOnlyDictionary<string, string?>? settings = null,
        string? secret = ClientSecret,
        ILoggerProvider? loggers = null,
        bool replaceHandlers = true)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            // The smallest budget the options allow, so a hanging endpoint fails quickly.
            [$"{EntraLoginOptions.SectionName}:HttpTimeoutSeconds"] = "1",
        };
        if (settings is null || !settings.ContainsKey("ClientId"))
        {
            values[$"{EntraLoginOptions.SectionName}:ClientId"] = ClientId;
        }

        foreach (var pair in settings ?? new Dictionary<string, string?>())
        {
            values[$"{EntraLoginOptions.SectionName}:{pair.Key}"] = pair.Value;
        }

        var services = new ServiceCollection();
        services.AddLogging(builder =>
        {
            if (loggers is not null)
            {
                builder.SetMinimumLevel(LogLevel.Trace).AddProvider(loggers);
            }
        });
        services.AddSingleton<ISecretProvider>(new EntraTestSecretProvider(secret));
        services.AddSingleton<TimeProvider>(Clock);
        services.AddEntraLogin(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        if (replaceHandlers)
        {
            services.AddHttpClient(EntraLoginHttpClients.TokenClient).ConfigurePrimaryHttpMessageHandler(() => TokenHandler);
            services.AddHttpClient(EntraLoginHttpClients.JwksClient).ConfigurePrimaryHttpMessageHandler(() => JwksHandler);
        }

        return services.BuildServiceProvider();
    }

    /// <summary>The keys document: every <see cref="Keys"/> entry as an RS256 verification key with its issuer.</summary>
    internal string JwksJson() => FakeEntraKey.JwksJson(Keys);

    private string Sign(EntraTokenSpec token, Dictionary<string, object> bag)
    {
        var now = Clock.UtcNow.UtcDateTime;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = token.Issuer ?? EntraEndpoints.IssuerOf(token.TenantId),
            Audience = token.Audience,
            NotBefore = now + token.NotBeforeOffset,
            Expires = now + token.ExpiresOffset,
            IssuedAt = now,
            Claims = bag,
            SigningCredentials = token.SigningCredentials ?? token.SigningKey.Credentials(token.OmitKeyId),
        };

        return new JsonWebTokenHandler { MapInboundClaims = false }.CreateToken(descriptor);
    }

    private static string Unsigned(Dictionary<string, object> bag)
    {
        // Hand-built on purpose: an unsigned token has no signature to create and must stay "alg none".
        var header = Base64UrlEncoder.Encode("""{"alg":"none","typ":"JWT"}""");

        return $"{header}.{Base64UrlEncoder.Encode(JsonSerializer.Serialize(bag))}.";
    }

    /// <summary>The provider as an <see cref="ILoginProvider"/> whose expected nonce is whatever <c>start</c> generated.</summary>
    private sealed class NonceFollowingProvider(EntraLoginProvider inner, FakeEntraIdp idp) : ILoginProvider
    {
        public string Name => inner.Name;

        public bool HiddenWithoutClient => inner.HiddenWithoutClient;

        public bool HasEndpoints => ((ILoginProvider)inner).HasEndpoints;

        public string? SettingsGroup => inner.SettingsGroup;

        public LoginClient? DeploymentClient => inner.DeploymentClient;

        public Uri BuildAuthorizationUrl(LoginAuthorizationRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            idp.ExpectedNonce = request.Nonce;

            return inner.BuildAuthorizationUrl(request);
        }

        public Task<LoginProviderResult> CompleteAsync(LoginCallbackRequest request, CancellationToken cancellationToken) =>
            inner.CompleteAsync(request, cancellationToken);
    }
}

/// <summary>The knobs of one minted token; every default is a valid login for <see cref="FakeEntraIdp.TenantId"/>.</summary>
internal sealed class EntraTokenSpec(FakeEntraKey signingKey)
{
    internal Guid TenantId { get; set; } = FakeEntraIdp.TenantId;

    internal Guid ObjectId { get; set; } = FakeEntraIdp.ObjectId;

    internal string Audience { get; set; } = FakeEntraIdp.ClientId;

    /// <summary>The <c>iss</c>; null means the v2.0 issuer of <see cref="TenantId"/>.</summary>
    internal string? Issuer { get; set; }

    internal TimeSpan NotBeforeOffset { get; set; } = TimeSpan.FromSeconds(-5);

    internal TimeSpan ExpiresOffset { get; set; } = TimeSpan.FromMinutes(5);

    internal FakeEntraKey SigningKey { get; set; } = signingKey;

    /// <summary>Overrides how the token is signed (a foreign key, an HMAC key, another algorithm).</summary>
    internal SigningCredentials? SigningCredentials { get; set; }

    internal bool Unsigned { get; set; }

    internal bool OmitKeyId { get; set; }
}

/// <summary>A runtime RSA key published under a <c>kid</c> with the per-key <c>issuer</c> Microsoft's keys document carries.</summary>
internal sealed class FakeEntraKey(string keyId = "entra-key-1", string? issuer = "https://login.microsoftonline.com/{tenantid}/v2.0")
{
    internal string KeyId { get; } = keyId;

    /// <summary>The published <c>issuer</c> (<c>{tenantid}</c> is Microsoft's template); null publishes none.</summary>
    internal string? Issuer { get; set; } = issuer;

    internal RSA Rsa { get; } = RSA.Create(2048);

    internal SigningCredentials Credentials(bool omitKeyId = false)
    {
        var key = new RsaSecurityKey(Rsa);
        if (!omitKeyId)
        {
            key.KeyId = KeyId;
        }

        return new SigningCredentials(key, SecurityAlgorithms.RsaSha256);
    }

    internal static string JwksJson(IEnumerable<FakeEntraKey> keys)
    {
        var entries = keys.Select(key =>
        {
            var parameters = key.Rsa.ExportParameters(includePrivateParameters: false);
            var issuer = key.Issuer is null ? string.Empty : $$""","issuer":{{JsonSerializer.Serialize(key.Issuer)}}""";

            return $$"""{"kty":"RSA","use":"sig","kid":"{{key.KeyId}}","alg":"RS256","n":"{{Base64UrlEncoder.Encode(parameters.Modulus!)}}","e":"{{Base64UrlEncoder.Encode(parameters.Exponent!)}}"{{issuer}}}""";
        });

        return $$"""{"keys":[{{string.Join(',', entries)}}]}""";
    }
}

/// <summary>Answers the Entra client secret from a fixed value, the way the environment secret provider would.</summary>
internal sealed class EntraTestSecretProvider(string? clientSecret) : ISecretProvider
{
    public ValueTask<string?> GetSecretAsync(string name, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(string.Equals(name, SecretNames.OidcEntraClientSecret, StringComparison.Ordinal) ? clientSecret : null);
}

/// <summary>An <see cref="HttpMessageHandler"/> stand-in whose answer a test may replace; records calls, URIs and bodies.</summary>
internal sealed class FakeEntraHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    private int _calls;

    internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Respond { get; set; } = respond;

    internal int Calls => Volatile.Read(ref _calls);

    internal System.Collections.Concurrent.ConcurrentQueue<string> Bodies { get; } = new();

    internal System.Collections.Concurrent.ConcurrentQueue<string> Uris { get; } = new();

    internal static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        Uris.Enqueue(request.RequestUri?.AbsoluteUri ?? string.Empty);

        if (request.Content is { } content)
        {
            Bodies.Enqueue(await content.ReadAsStringAsync(cancellationToken));
        }

        return await Respond(request, cancellationToken);
    }
}
