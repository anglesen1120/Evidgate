using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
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
/// <see cref="JwksJson"/>; the token handler returns <see cref="TokenResponder"/>'s answer.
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

    private string _currentToken = string.Empty;

    internal OperatorHttpTestHost(
        DatabaseFixture fixture,
        Dictionary<string, string?>? extraConfiguration = null,
        string? operatorConnectionString = null,
        string? assuranceCheckedOn = "2026-10-20",
        bool includeAssurance = true)
    {
        _fixture = fixture;
        _connectionString = fixture.AppConnectionString;
        _operatorConnectionString = operatorConnectionString ?? fixture.OperatorAuthConnectionString;
        _assuranceCheckedOn = assuranceCheckedOn;
        _includeAssurance = includeAssurance;
        _extraConfiguration = extraConfiguration ?? new Dictionary<string, string?>(StringComparer.Ordinal);

        _clock = new MutableTimeProvider(GoogleTestHarness.Now);
        Keys = new GoogleTestKeys("operator-key-" + Guid.NewGuid().ToString("N"));
        Tokens = new GoogleTokenFactory(_clock, Keys);
        JwksJson = Keys.JwksJson();
        TokenResponder = _ => GoogleTestHttpHandler.Json(TokenBody(_currentToken));
    }

    internal MutableTimeProvider Clock => _clock;

    internal GoogleTestKeys Keys { get; }

    internal GoogleTokenFactory Tokens { get; }

    internal string JwksJson { get; }

    internal Func<HttpRequestMessage, HttpResponseMessage> TokenResponder { get; set; }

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
        string? actorSubject = null)
    {
        _currentToken = token ?? MintToken(
            nonce ?? pending.Nonce,
            actorSubject ?? Subject,
            tweak);
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "/internal/operator/auth/callback?state=" + Uri.EscapeDataString(state ?? pending.State)
            + (code is null ? string.Empty : "&code=" + Uri.EscapeDataString(code)));
        request.Headers.Add("Cookie", $"{OperatorSignIn.StateCookieName}={pending.StateCookie}");
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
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
            services.AddHttpClient(OperatorSignIn.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() =>
                    new GoogleTestHttpHandler((request, _) =>
                        Task.FromResult(TokenResponder(request))));
            services.AddHttpClient(GoogleLoginHttpClients.JwksClient)
                .ConfigurePrimaryHttpMessageHandler(() =>
                    new GoogleTestHttpHandler((_, _) => Task.FromResult(
                        GoogleTestHttpHandler.Json(JwksJson))));
        });
    }
}
