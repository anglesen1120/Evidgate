using System.Net.Http.Headers;
using System.Security.Cryptography;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Isolation.Tests.Api;

/// <summary>
/// The real Api composition (<c>Program</c> → <c>ApiHost</c>) over one migrated database for
/// the 02.9.1-T1 API isolation suite: the production routes, the C2 pipeline, the real
/// <c>TenantResolutionFilter</c>/<c>TenantResolver</c>, the real permission evaluator (never a
/// grant-all stand-in) and the real <c>ci_producer</c> bearer authenticator.
/// </summary>
/// <remarks>
/// <para>
/// Modelled on <c>tests/Tenancy.IntegrationTests/TenancyApiFactory.cs</c> in its <c>Ci</c>
/// mode. The one stand-in is <see cref="MemberHeaderAuthenticator"/>: no session
/// authenticator exists until 02.3.2 ships (<c>ApiHost.cs</c> registers none), so a member is
/// identified from <see cref="UserHeader"/>/<see cref="EmailHeader"/>. Everything after
/// identification — the org a request names, membership, project scope, permissions — is
/// decided by production code against the database.
/// </para>
/// <para>
/// Authenticators compose: <c>TenantResolutionFilter</c> takes every registered
/// <see cref="ICallerAuthenticator"/> and uses the first that recognises the request. The
/// header stand-in returns null for a request without <see cref="UserHeader"/>, so a
/// <c>Authorization: Bearer &lt;ci_producer JWT&gt;</c> request reaches the module's own
/// <c>CiProducerAuthenticator</c> unchanged.
/// </para>
/// <para>
/// The boot isolation self-check (<c>EVIDGATE:Isolation:SelfCheck</c>) is left at its
/// production default (on), so the host refuses to start against a database whose tenant
/// tables lost their protection.
/// </para>
/// </remarks>
public sealed class IsolationApiFactory : WebApplicationFactory<Program>
{
    /// <summary>The stand-in member credential: the user's id.</summary>
    public const string UserHeader = "X-Test-User";

    /// <summary>The stand-in member credential: the user's address (optional).</summary>
    public const string EmailHeader = "X-Test-Email";

    /// <summary>The production org selector for member callers (00 §9.1).</summary>
    public const string OrgHeader = "X-Evidgate-Org";

    /// <summary>The issuer the host signs <c>ci_producer</c> tokens with.</summary>
    public const string CiIssuer = "evidgate-test";

    /// <summary>The audience of the host's <c>ci_producer</c> tokens.</summary>
    public const string CiAudience = "evidgate-test-aud";

    private readonly string _connectionString;
    private readonly IReadOnlyDictionary<string, string?>? _configuration;
    private readonly Action<IServiceCollection>? _services;

    // Synthetic per-run keys, never shared with a real deployment.
    private readonly byte[] _signingKey = RandomNumberGenerator.GetBytes(32);
    private readonly byte[] _pepper = RandomNumberGenerator.GetBytes(32);

    /// <summary>Creates a host over <paramref name="appConnectionString"/> (the <c>evidgate_app</c> login).</summary>
    /// <param name="appConnectionString">The application-role connection string of a migrated database.</param>
    /// <param name="configuration">Settings added over the defaults.</param>
    /// <param name="services">Registrations applied after the production ones.</param>
    public IsolationApiFactory(
        string appConnectionString,
        IReadOnlyDictionary<string, string?>? configuration = null,
        Action<IServiceCollection>? services = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(appConnectionString);
        _connectionString = appConnectionString;
        _configuration = configuration;
        _services = services;
    }

    /// <summary>
    /// The host must run as <c>evidgate_app</c> — not a superuser and not <c>bypassrls</c> — or every refusal probe
    /// would be meaningless. The check opens the host's own connection string, so a fixture that swapped in the
    /// owner string fails setup instead of passing green.
    /// </summary>
    public static async Task AssertHostRoleAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "select current_user::text, rolsuper, rolbypassrls from pg_catalog.pg_roles where rolname = current_user",
            connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("the isolation fixture could not read the host role's attributes");
        }

        var user = reader.GetString(0);
        var superuser = reader.GetBoolean(1);
        var bypassRls = reader.GetBoolean(2);
        if (!string.Equals(user, "evidgate_app", StringComparison.Ordinal) || superuser || bypassRls)
        {
            throw new InvalidOperationException(
                $"the isolation fixture must run as evidgate_app without rolsuper/rolbypassrls, but the host connection is '{user}' (rolsuper={superuser}, rolbypassrls={bypassRls})");
        }
    }

    /// <summary>
    /// A client authenticated as <paramref name="user"/> (the member stand-in headers) naming
    /// <paramref name="orgId"/> in <c>X-Evidgate-Org</c>. Clients are owned by the factory and
    /// released with it; disposing one early is allowed.
    /// </summary>
    public HttpClient MemberClient(IsolationUser user, Guid orgId)
    {
        ArgumentNullException.ThrowIfNull(user);

        var client = AnonymousClient();
        client.DefaultRequestHeaders.Add(UserHeader, user.UserId.ToString());
        client.DefaultRequestHeaders.Add(EmailHeader, user.Email);
        client.DefaultRequestHeaders.Add(OrgHeader, orgId.ToString());
        return client;
    }

    /// <summary>A client with no credential at all.</summary>
    public HttpClient AnonymousClient() => CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    /// <summary>A client presenting <paramref name="bearerToken"/> as <c>Authorization: Bearer</c>.</summary>
    public HttpClient ServiceClient(string bearerToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(bearerToken);

        var client = AnonymousClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        return client;
    }

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.UseEnvironment("Production");
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["EVIDGATE:Database:ConnectionString"] = _connectionString,
                ["EVIDGATE:Runs:Cancel:SoftStopDelay"] = "00:00:30",
                ["EVIDGATE:Runs:Cancel:KillDelay"] = "00:02:00",

                // The production default; custom roles stay off (POST /v1/roles is refused).
                ["EVIDGATE:Identity:CustomRolesEnabled"] = "false",

                ["EVIDGATE:Ci:SigningKey"] = Convert.ToBase64String(_signingKey),
                ["EVIDGATE:Ci:Issuer"] = CiIssuer,
                ["EVIDGATE:Ci:Audience"] = CiAudience,
                ["EVIDGATE:Ci:Pepper"] = Convert.ToBase64String(_pepper),
                ["EVIDGATE:Ci:PepperVersion"] = "2",
                // Route walks compare authorization outcomes, not attempt budgets shared by the test hosts.
                ["EVIDGATE:Identity:RateLimits:LoginLimit"] = "1000",
                ["EVIDGATE:Identity:RateLimits:LinkLimit"] = "1000",
                ["EVIDGATE:Identity:RateLimits:InviteLimit"] = "1000",
                ["EVIDGATE:Identity:RateLimits:CiExchangeLimit"] = "1000",
                // 02.1.2-T2: the invite routes mint a token, so the pepper must exist (see IdentityApiFactory).
                ["EVIDGATE:Invite:Pepper"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            }));

        if (_configuration is not null)
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(_configuration));
        }

        // Added after the modules' registrations, so the production ci_producer authenticator
        // stays first in the enumeration and keeps owning every Bearer request.
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<ICallerAuthenticator, MemberHeaderAuthenticator>();
            _services?.Invoke(services);
        });
    }

    /// <summary>
    /// The member stand-in until 02.3.2's session authenticator: <see cref="UserHeader"/> becomes a
    /// member principal; any other request is left to the next authenticator.
    /// </summary>
    private sealed class MemberHeaderAuthenticator : ICallerAuthenticator
    {
        /// <inheritdoc />
        public ValueTask<AuthenticatedCaller?> AuthenticateAsync(ICallerRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);

            if (!Guid.TryParse(request.Header(UserHeader), out var user))
            {
                return ValueTask.FromResult<AuthenticatedCaller?>(null);
            }

            var email = request.Header(EmailHeader);

            return ValueTask.FromResult<AuthenticatedCaller?>(new AuthenticatedCaller(
                RequestPrincipal.Member(user, string.IsNullOrEmpty(email) ? null : email)));
        }
    }
}
