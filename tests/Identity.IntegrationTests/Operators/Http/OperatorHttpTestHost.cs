using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Identity.Login;
using Evidgate.Modules.Identity.Login.Google;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Testing;
using Identity.IntegrationTests.Login;
using Identity.IntegrationTests.Login.Google;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>The cookies and The body of one successful operator sign-in.</summary>
internal sealed record SignedInOperator(
    string SessionCookie,
    string XsrfToken,
    string AntiforgeryCookie)
{
    internal string CookieHeader =>
        $"{OperatorSessions.CookieName}={SessionCookie}; "
        + $"XSRF-TOKEN={XsrfToken}; __Host-evidgate_af={AntiforgeryCookie}";
}

/// <summary>The pending state a start response wrote, decoded from the protected cookie.</summary>
internal sealed record PendingOperatorSignIn(
    string State,
    string Nonce,
    string Verifier,
    string StateCookie,
    string CodeChallenge);

/// <summary>
/// A real Api host over the shared migrated database with operator sign-in configured and only the
/// two Google HTTP handlers replaced by notification fakes. The JWKS handler returns
/// <see cref="JwksJson"/>; the token handler answers like Google's token endpoint: it refuses
/// unless the presented <c>code_verifier</c> hashes to the <c>code_challenge</c> the provider was
/// given at start, and only then returns the ID token. <see cref="TokenResponder"/> replaces it.
/// With <c>tenantSurface</c> the same host also serves customer sign-in (a scripted provider named
/// <c>google</c>) and CI token exchange, so credentials of every class share one pepper and database.
/// Every tenant transaction the host opens is counted in <see cref="TenantScopes"/>.
/// </summary>
internal sealed class OperatorHttpTestHost : WebApplicationFactory<Program>
{
    internal const string Origin = "https://operator.evidgate.test";
    internal const string HostedDomain = "evidgate-staff.test";
    internal const string ClientId = "operator-test-client.apps.googleusercontent.com";
    internal const string Subject = "operator-subject-1";
    internal const string Issuer = GoogleEndpoints.Issuer;

    private readonly DatabaseFixture _fixture;
    private readonly MutableTimeProvider _clock;
    private readonly string _connectionString;
    private readonly string? _operatorConnectionString;
    private readonly string? _assuranceCheckedOn;
    private readonly bool _includeAssurance;
    private readonly Dictionary<string, string?> _extraConfiguration;
    private readonly bool _tenantSurface;
    private readonly Action<IServiceCollection>? _configureServices;
    private readonly ConcurrentDictionary<string, string> _challengeByCode = new(StringComparer.Ordinal);

    private string _currentToken = string.Empty;

    internal OperatorHttpTestHost(
        DatabaseFixture fixture,
        Dictionary<string, string?>? extraConfiguration = null,
        string? operatorConnectionString = null,
        string? assuranceCheckedOn = "2026-10-20",
        bool includeAssurance = true,
        bool tenantSurface = false,
        DateTimeOffset? clockStart = null,
        Action<IServiceCollection>? configureServices = null)
    {
        _tenantSurface = tenantSurface;
        _configureServices = configureServices;
        _fixture = fixture;
        _connectionString = fixture.AppConnectionString;
        _operatorConnectionString = operatorConnectionString ?? fixture.OperatorAuthConnectionString;
        _assuranceCheckedOn = assuranceCheckedOn;
        _includeAssurance = includeAssurance;
        _extraConfiguration = extraConfiguration ?? new Dictionary<string, string?>(StringComparer.Ordinal);

        _clock = new MutableTimeProvider(clockStart ?? GoogleTestHarness.Now);
        Keys = new GoogleTestKeys("operator-key-" + Guid.NewGuid().ToString("N"));
        Tokens = new GoogleTokenFactory(_clock, Keys);
        JwksJson = Keys.JwksJson();
        TokenResponder = ExchangeCodeAsync;
    }

    internal MutableTimeProvider Clock => _clock;

    internal DatabaseFixture Fixture => _fixture;

    /// <summary>The scripted customer login provider of a host built with <c>tenantSurface</c>.</summary>
    internal FakeLoginProvider TenantLogin { get; } = new("google");

    /// <summary>The tenant transactions this host has opened so far.</summary>
    internal CountingTenantScopeFactory TenantScopes => Services.GetRequiredService<CountingTenantScopeFactory>();

    internal GoogleTestKeys Keys { get; }

    internal GoogleTokenFactory Tokens { get; }

    internal string JwksJson { get; }

    internal Func<HttpRequestMessage, Task<HttpResponseMessage>> TokenResponder { get; set; }

    /// <summary>The S256 challenge of <paramref name="verifier"/>, computed here and not by the code under test.</summary>
    internal static string ChallengeOf(string verifier) =>
        WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private async Task<HttpResponseMessage> ExchangeCodeAsync(HttpRequestMessage request)
    {
        var form = QueryHelpers.ParseQuery(
            await request.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var verifier = form["code_verifier"].ToString();

        return _challengeByCode.TryGetValue(form["code"].ToString(), out var challenge)
            && verifier.Length > 0
            && string.Equals(ChallengeOf(verifier), challenge, StringComparison.Ordinal)
                ? GoogleTestHttpHandler.Json(TokenBody(_currentToken))
                : GoogleTestHttpHandler.Json("{\"error\":\"invalid_grant\"}", HttpStatusCode.BadRequest);
    }

    internal string MintToken(
        string nonce,
        string subject = Subject,
        Action<GoogleTokenSigning, Dictionary<string, object>>? tweak = null) =>
        Tokens.Mint((signing, claims) =>
        {
            signing.KeyId = Keys.KeyId;
            signing.Audience = ClientId;
            claims["nonce"] = nonce;
            claims["sub"] = subject;
            claims["hd"] = HostedDomain;
            tweak?.Invoke(signing, claims);
        });

    internal HttpClient CreateOperatorClient() =>
        CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(Origin, UriKind.Absolute),
            AllowAutoRedirect = false,
            HandleCookies = false,
        });

    internal async Task<PendingOperatorSignIn> StartAsync(
        HttpClient client, string? returnUrl = null, bool expectSuccess = true)
    {
        using var response = await client.GetAsync(
            "/internal/operator/auth/start" + (returnUrl is null ? string.Empty : "?returnUrl=" + Uri.EscapeDataString(returnUrl)),
            TestContext.Current.CancellationToken);
        ShouldBeNoStore(response);

        if (!expectSuccess)
        {
            return new PendingOperatorSignIn(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);
        }

        response.StatusCode.ShouldBe(HttpStatusCode.Found);
        var location = response.Headers.Location;
        location.ShouldNotBeNull();
        location.AbsoluteUri.ShouldStartWith("https://accounts.google.com/");

        var query = QueryHelpers.ParseQuery(location.Query);
        query["client_id"].ToString().ShouldBe(ClientId);
        query["redirect_uri"].ToString().ShouldBe(Origin + "/internal/operator/auth/callback");
        query["response_type"].ToString().ShouldBe("code");
        query["code_challenge_method"].ToString().ShouldBe("S256");

        var stateCookie = SetCookies(response).GetValueOrDefault(OperatorSignIn.StateCookieName);
        stateCookie.ShouldNotBeNullOrEmpty();
        var protector = Services.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector(OperatorSignIn.StateCookiePurpose);
        using var document = JsonDocument.Parse(protector.Unprotect(stateCookie));
        var state = document.RootElement.GetProperty("State").GetString()!;
        state.ShouldBe(query["state"].ToString());
        return new PendingOperatorSignIn(
            state,
            document.RootElement.GetProperty("Nonce").GetString()!,
            document.RootElement.GetProperty("Verifier").GetString()!,
            stateCookie,
            query["code_challenge"].ToString());
    }

    internal async Task<HttpResponseMessage> CallbackAsync(
        HttpClient client,
        PendingOperatorSignIn pending,
        string? code = "authorization-code",
        string? state = null,
        string? nonce = null,
        string? token = null,
        Action<GoogleTokenSigning, Dictionary<string, object>>? tweak = null,
        string? actorSubject = null,
        string? codeChallenge = null,
        string? stateCookie = null,
        Action<HttpRequestMessage>? configure = null)
    {
        _currentToken = token ?? MintToken(
            nonce ?? pending.Nonce,
            actorSubject ?? Subject,
            tweak);
        if (code is not null)
        {
            // What the provider holds for this code: the challenge it was given at start, unless a case
            // breaks that pairing on purpose.
            _challengeByCode[code] = codeChallenge ?? pending.CodeChallenge;
        }
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "/internal/operator/auth/callback?state=" + Uri.EscapeDataString(state ?? pending.State)
            + (code is null ? string.Empty : "&code=" + Uri.EscapeDataString(code)));
        request.Headers.Add("Cookie", $"{OperatorSignIn.StateCookieName}={stateCookie ?? pending.StateCookie}");
        configure?.Invoke(request);
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        ShouldBeNoStore(response);
        return response;
    }

    /// <summary>Asserts the response sent <c>Cache-Control: no-store</c>; an absent header fails too.</summary>
    internal static void ShouldBeNoStore(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);

        response.Headers.CacheControl.ShouldNotBeNull("the response must send Cache-Control: no-store");
        response.Headers.CacheControl.NoStore.ShouldBeTrue();
    }

    internal async Task<SignedInOperator> SignInAsync(
        HttpClient client,
        string subject = Subject,
        Action<GoogleTokenSigning, Dictionary<string, object>>? tweak = null)
    {
        var pending = await StartAsync(client);
        using var callback = await CallbackAsync(client, pending, tweak: tweak, actorSubject: subject);
        callback.StatusCode.ShouldBe(HttpStatusCode.Found);
        callback.Headers.Location!.ToString().ShouldBe("/internal/operator/session");

        return SessionCookies(callback);
    }

    internal static SignedInOperator SessionCookies(HttpResponseMessage response)
    {
        var cookies = SetCookies(response);
        return new SignedInOperator(
            cookies.GetValueOrDefault(OperatorSessions.CookieName)!,
            cookies.GetValueOrDefault("XSRF-TOKEN")!,
            cookies.GetValueOrDefault("__Host-evidgate_af")!);
    }

    internal static Dictionary<string, string> SetCookies(HttpResponseMessage response)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!response.Headers.TryGetValues("Set-Cookie", out var values))
        {
            return result;
        }

        foreach (var value in values)
        {
            var pair = value.Split(';', 2)[0];
            var equals = pair.IndexOf('=');
            if (equals > 0)
            {
                result[pair[..equals]] = pair[(equals + 1)..];
            }
        }

        return result;
    }

    internal static string TokenBody(string token) =>
        JsonSerializer.Serialize(new Dictionary<string, string>(StringComparer.Ordinal) { ["id_token"] = token });

    internal async Task SeedOperatorAsync(string subject = Subject)
    {
        await using var connection = new Npgsql.NpgsqlConnection(_fixture.OwnerConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            insert into public.platform_operator (issuer, subject, state)
            values (@issuer, @subject, 'enabled')
            on conflict (issuer, subject) do update set state = 'enabled', disabled_at = null
            """;
        command.Parameters.AddWithValue("@issuer", Issuer);
        command.Parameters.AddWithValue("@subject", subject);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    internal async Task DisableOperatorAsync(string subject = Subject)
    {
        await using var connection = new Npgsql.NpgsqlConnection(_fixture.OwnerConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "select evidgate.platform_operator_manage('disable', @issuer, @subject, @actor)";
        command.Parameters.AddWithValue("@issuer", Issuer);
        command.Parameters.AddWithValue("@subject", subject);
        command.Parameters.AddWithValue("@actor", Guid.CreateVersion7());
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    internal async Task<long> SessionCountAsync(string subject = Subject)
    {
        await using var connection = new Npgsql.NpgsqlConnection(_fixture.OwnerConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            select count(*)
              from public.platform_operator_session s
              join public.platform_operator o on o.id = s.operator_id
             where o.issuer = @issuer and o.subject = @subject
            """;
        command.Parameters.AddWithValue("@issuer", Issuer);
        command.Parameters.AddWithValue("@subject", subject);
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    internal async Task<long> LiveSessionCountAsync(string subject = Subject)
    {
        await using var connection = new Npgsql.NpgsqlConnection(_fixture.OwnerConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            select count(*)
              from public.platform_operator_session s
              join public.platform_operator o on o.id = s.operator_id
             where o.issuer = @issuer and o.subject = @subject and s.revoked_at is null
            """;
        command.Parameters.AddWithValue("@issuer", Issuer);
        command.Parameters.AddWithValue("@subject", subject);
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    internal async Task<long> AuditCountAsync(string subject = Subject)
    {
        await using var connection = new Npgsql.NpgsqlConnection(_fixture.OwnerConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            select count(*)
              from public.platform_operator_audit a
              join public.platform_operator o on o.id = a.operator_id
             where o.issuer = @issuer and o.subject = @subject
            """;
        command.Parameters.AddWithValue("@issuer", Issuer);
        command.Parameters.AddWithValue("@subject", subject);
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    internal async Task<Guid> OperatorIdAsync(string subject = Subject)
    {
        await using var connection = new Npgsql.NpgsqlConnection(_fixture.OwnerConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "select id from public.platform_operator where issuer = @issuer and subject = @subject";
        command.Parameters.AddWithValue("@issuer", Issuer);
        command.Parameters.AddWithValue("@subject", subject);
        return (Guid)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    internal async Task ExecuteOwnerSqlAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new Npgsql.NpgsqlConnection(_fixture.OwnerConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await ExecuteSqlAsync(connection, sql, parameters);
    }

    /// <summary>For a seed that switches the user triggers off, which only the superuser may do.</summary>
    internal async Task ExecuteSuperuserSqlAsync(string sql, params (string Name, object Value)[] parameters)
    {
        var database = new Npgsql.NpgsqlConnectionStringBuilder(_fixture.OwnerConnectionString).Database!;
        await using var connection = await _fixture.OpenSuperuserAsync(database, TestContext.Current.CancellationToken);
        await ExecuteSqlAsync(connection, sql, parameters);
    }

    private static async Task ExecuteSqlAsync(
        Npgsql.NpgsqlConnection connection, string sql, (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["EVIDGATE:Database:ConnectionString"] = _connectionString,
                ["EVIDGATE:Login:PublicBaseUrl"] = "https://customer.evidgate.test",
                ["EVIDGATE:Login:StateLifetimeSeconds"] = "600",
                ["EVIDGATE:Login:RetryAfterSeconds"] = "30",
                ["EVIDGATE:Operator:Origin"] = Origin,
                ["EVIDGATE:Operator:ClientId"] = ClientId,
                ["EVIDGATE:Operator:HostedDomain"] = HostedDomain,
                ["EVIDGATE:OPERATOR:CLIENTSECRET"] = "operator-client-secret-test",
                ["EVIDGATE:SESSION:PEPPER"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                ["EVIDGATE:Identity:RateLimits:LoginLimit"] = "1000",
                ["EVIDGATE:Identity:RateLimits:LinkLimit"] = "1000",
                ["EVIDGATE:Identity:RateLimits:InviteLimit"] = "1000",
                ["EVIDGATE:Identity:RateLimits:CiExchangeLimit"] = "1000",
                ["EVIDGATE:Runs:Cancel:SoftStopDelay"] = "00:00:30",
                ["EVIDGATE:Runs:Cancel:KillDelay"] = "00:02:00",
                ["EVIDGATE:Isolation:SelfCheck"] = "Disabled",
            };
            if (_operatorConnectionString is not null)
            {
                settings["EVIDGATE:OPERATOR:CONNECTIONSTRING"] = _operatorConnectionString;
            }

            if (_tenantSurface)
            {
                var ci = CiKeyMaterial.Create();
                settings["EVIDGATE:Ci:SigningKey"] = ci.SigningKey;
                settings["EVIDGATE:Ci:Issuer"] = CiKeyMaterial.Issuer;
                settings["EVIDGATE:Ci:Audience"] = CiKeyMaterial.Audience;
                settings["EVIDGATE:Ci:Pepper"] = ci.Pepper;
                settings["EVIDGATE:Ci:PepperVersion"] = "2";
                settings["EVIDGATE:Invite:Pepper"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            }

            if (_includeAssurance)
            {
                settings["EVIDGATE:Operator:Assurance:CheckedBy"] = "owner";
                settings["EVIDGATE:Operator:Assurance:CheckedOn"] = _assuranceCheckedOn;
                settings["EVIDGATE:Operator:Assurance:Evidence"] = "ticket-operator-assurance";
            }

            foreach (var item in _extraConfiguration)
            {
                settings[item.Key] = item.Value;
            }

            configuration.AddInMemoryCollection(settings);
        });

        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(_clock);
            if (_tenantSurface)
            {
                services.RemoveAll<ILoginProvider>();
                services.AddSingleton<ILoginProvider>(TenantLogin);
            }

            // The real factory behind a counter: a refused operator request must never open a tenant transaction.
            services.RemoveAll<ITenantScopeFactory>();
            services.RemoveAll<ITenantScopeAccessor>();
            services.AddSingleton(provider => new CountingTenantScopeFactory(
                new NpgsqlTenantScopeFactory(
                    provider.GetRequiredService<Npgsql.NpgsqlDataSource>(),
                    provider.GetRequiredService<ISupportReadAccessor>())));
            services.AddSingleton<ITenantScopeFactory>(provider => provider.GetRequiredService<CountingTenantScopeFactory>());
            services.AddSingleton<ITenantScopeAccessor>(provider => provider.GetRequiredService<CountingTenantScopeFactory>());

            services.AddHttpClient(OperatorSignIn.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() =>
                    new GoogleTestHttpHandler((request, _) => TokenResponder(request)));
            services.AddHttpClient(GoogleLoginHttpClients.JwksClient)
                .ConfigurePrimaryHttpMessageHandler(() =>
                    new GoogleTestHttpHandler((_, _) => Task.FromResult(
                        GoogleTestHttpHandler.Json(JwksJson))));
            _configureServices?.Invoke(services);
        });
    }
}
