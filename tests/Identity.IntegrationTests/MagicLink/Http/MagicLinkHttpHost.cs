using System.Collections.Concurrent;
using System.Security.Cryptography;
using Evidgate.Modules.Identity.Login.MagicLink;
using Evidgate.Testing;
using Identity.IntegrationTests.Sessions.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Identity.IntegrationTests.MagicLink.Http;

/// <summary>
/// A capturing mail seam: records what the request route would send, and can be told to throw so the
/// "seam failure must not change the 202" contract is exercised with a real exception object.
/// </summary>
internal sealed class CapturingMagicLinkMail : IMagicLinkMail
{
    private readonly ConcurrentQueue<MagicLinkMail> _messages = new();

    /// <summary>When set, <see cref="Post"/> throws this exception instead of recording the message.</summary>
    internal Exception? ThrowOnPost { get; set; }

    /// <summary>Every message handed over since the last reset.</summary>
    internal IReadOnlyList<MagicLinkMail> Messages => [.. _messages];

    /// <summary>Forgets recorded messages.</summary>
    internal void Clear() => _messages.Clear();

    /// <inheritdoc />
    public void Post(MagicLinkMail mail)
    {
        if (ThrowOnPost is { } failure)
        {
            throw failure;
        }

        _messages.Enqueue(mail);
    }
}

/// <summary>
/// The real Api host over the harness database, with the e-mail sign-in link provisioned the way a deployment
/// is (or deliberately without one of its three provisioning pieces), a capturing mail seam and a statement /
/// log capture. Rate budgets are wide unless a case asks for a tight one.
/// </summary>
internal sealed class MagicLinkHttpHost : WebApplicationFactory<Program>
{
    internal const string PublicBaseUrl = "https://app.evidgate.test";
    internal const string MagicCookieName = "__Host-evidgate_magic";
    internal const string SessionCookieName = "__Host-evidgate_session";

    private readonly string _connectionString;
    private readonly string? _magicPepper;
    private readonly IMagicLinkMail? _mail;
    private readonly ILoggerProvider? _logProvider;
    private readonly int _requestLimit;
    private readonly int _verifyLimit;
    private readonly string? _publicBaseUrl;
    private readonly string _environment;
    private readonly bool _emailEnabled;
    private readonly string? _suppressionPepper;
    private readonly Action<IServiceCollection>? _configureServices;

    private MagicLinkHttpHost(
        DatabaseFixture fixture,
        bool withPepper,
        IMagicLinkMail? mail,
        ILoggerProvider? logProvider,
        int requestLimit,
        int verifyLimit,
        bool withPublicBaseUrl,
        string environment,
        bool emailEnabled,
        string? suppressionPepper,
        Action<IServiceCollection>? configureServices)
    {
        _publicBaseUrl = withPublicBaseUrl ? PublicBaseUrl : null;
        _environment = environment;
        _emailEnabled = emailEnabled;
        _suppressionPepper = suppressionPepper;
        _configureServices = configureServices;
        _connectionString = fixture.AppConnectionString;
        _magicPepper = withPepper
            ? Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            : null;
        _mail = mail;
        _logProvider = logProvider;
        _requestLimit = requestLimit;
        _verifyLimit = verifyLimit;

        // HTTPS as deployed: the antiforgery pair a session issue mints is refused over plain http. Cookies are
        // sent only where a case states them, so "another browser" is a request without one.
        ClientOptions.BaseAddress = new Uri("https://localhost");
        ClientOptions.HandleCookies = false;
        ClientOptions.AllowAutoRedirect = false;
    }

    /// <summary>Every SQL statement the app role executed through this host's data source.</summary>
    internal StatementLog Statements { get; } = new();

    /// <summary>The one pepper this host configured, when it has one.</summary>
    internal string? MagicPepper => _magicPepper;

    /// <summary>Starts a host; pass <paramref name="mail"/> null to test the missing seam.</summary>
    internal static MagicLinkHttpHost Start(
        DatabaseFixture fixture,
        bool withPepper = true,
        IMagicLinkMail? mail = null,
        ILoggerProvider? logProvider = null,
        int requestLimit = 1000,
        int verifyLimit = 1000,
        bool withPublicBaseUrl = true,
        string environment = "Production",
        bool emailEnabled = false,
        string? suppressionPepper = null,
        Action<IServiceCollection>? configureServices = null)
    {
        ArgumentNullException.ThrowIfNull(fixture);

        return new MagicLinkHttpHost(
            fixture,
            withPepper,
            mail,
            logProvider,
            requestLimit,
            verifyLimit,
            withPublicBaseUrl,
            environment,
            emailEnabled,
            suppressionPepper,
            configureServices);
    }

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseEnvironment(_environment);

        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Database:ConnectionString"] = _connectionString,
            ["EVIDGATE:SESSION:PEPPER"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["EVIDGATE:SESSION:PEPPERVERSION"] = "3",
            ["EVIDGATE:SESSION:IDLESECONDS"] = "600",
            ["EVIDGATE:SESSION:ABSOLUTESECONDS"] = "3600",
            ["EVIDGATE:Login:PublicBaseUrl"] = _publicBaseUrl,
            ["EVIDGATE:Notifications:EmailEnabled"] = _emailEnabled ? "true" : "false",
            ["EVIDGATE:Notifications:From"] = "Evidgate <no-reply@evidgate.test>",
            ["EVIDGATE:Login:StateLifetimeSeconds"] = "600",
            ["EVIDGATE:Login:RetryAfterSeconds"] = "30",
            ["EVIDGATE:Invite:Pepper"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["EVIDGATE:MagicLink:PepperVersion"] = "1",
            ["EVIDGATE:Identity:RateLimits:LoginLimit"] = "1000",
            ["EVIDGATE:Identity:RateLimits:LinkLimit"] = "1000",
            ["EVIDGATE:Identity:RateLimits:InviteLimit"] = "1000",
            ["EVIDGATE:Identity:RateLimits:CiExchangeLimit"] = "1000",
            ["EVIDGATE:Identity:RateLimits:MagicLinkRequestLimit"] = _requestLimit.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["EVIDGATE:Identity:RateLimits:MagicLinkRequestWindowSeconds"] = "900",
            ["EVIDGATE:Identity:RateLimits:MagicLinkVerifyLimit"] = _verifyLimit.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["EVIDGATE:Identity:RateLimits:MagicLinkVerifyWindowSeconds"] = "900",
            ["EVIDGATE:Isolation:SelfCheck"] = "Disabled",
            ["EVIDGATE:Runs:Cancel:SoftStopDelay"] = "00:00:30",
            ["EVIDGATE:Runs:Cancel:KillDelay"] = "00:02:00",
        };

        if (_magicPepper is not null)
        {
            values["EVIDGATE:MAGICLINK:PEPPER"] = _magicPepper;
        }

        if (_suppressionPepper is not null)
        {
            values[Evidgate.BuildingBlocks.SharedKernel.Secrets.SecretNames.ToConfigurationKey(
                Evidgate.BuildingBlocks.SharedKernel.Secrets.SecretNames.NotificationSuppressionPepper)] = _suppressionPepper;
        }

        if (_emailEnabled)
        {
            values.TryAdd(
                Evidgate.BuildingBlocks.SharedKernel.Secrets.SecretNames.ToConfigurationKey(
                    Evidgate.BuildingBlocks.SharedKernel.Secrets.SecretNames.NotificationSuppressionPepper),
                Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
            values[Evidgate.BuildingBlocks.SharedKernel.Secrets.SecretNames.ToConfigurationKey(
                Evidgate.BuildingBlocks.SharedKernel.Secrets.SecretNames.ResendApiKey)] = "re_test_key";
        }

        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(values));

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<NpgsqlDataSource>();
            services.AddSingleton(_ => new NpgsqlDataSourceBuilder(_connectionString)
                .UseLoggerFactory(Statements)
                .Build());

            if (_mail is not null)
            {
                services.AddSingleton(_mail);
                services.AddSingleton<IMagicLinkMail>(_mail);
            }

            if (_logProvider is not null)
            {
                services.AddSingleton(_logProvider);
            }

            _configureServices?.Invoke(services);
        });
    }
}
