using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>The test-only settings groups and the shared host/database world of the platform-settings HTTP suites.</summary>
internal static class PlatformSettingsGroups
{
    internal const string Default = "test.settings";
    internal const string Other = "test.other";
    internal const string Limit = "limit";
    internal const string Mode = "mode";
    internal const string LimitKey = "Test:Settings:Limit";
    internal const string ModeKey = "Test:Settings:Mode";
    internal const string SecretSlot = "api_key";
    internal const int DefaultLimit = 25;
    internal const string DefaultMode = "alpha";

    /// <summary>Declares one test group; its baseline is read from this host's configuration.</summary>
    internal static PlatformSettingsGroup Declare(
        IServiceProvider services,
        string name,
        Func<JsonElement, CancellationToken, ValueTask<bool>>? check = null)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var limit = int.Parse(
            configuration[LimitKey] ?? DefaultLimit.ToString(CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture);
        var mode = configuration[ModeKey] ?? DefaultMode;

        return new PlatformSettingsGroup(
            name,
            schemaVersion: 1,
            fields:
            [
                new PlatformSettingField(Limit, PlatformSettingKind.WholeNumber, LimitKey, Minimum: 1, Maximum: 1000),
                new PlatformSettingField(Mode, PlatformSettingKind.Text, ModeKey, MaxLength: 64),
            ],
            baseline: new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [Limit] = limit,
                [Mode] = mode,
            },
            secretSlots: [new PlatformSecretSlot(SecretSlot, MaxLength: 256)],
            check: check is null
                ? null
                : async (candidate, cancellationToken) =>
                    await check(candidate.Proposed, cancellationToken)
                        ? null
                        : Error.Unprocessable("settings_check_failed", "the values did not pass the group's check"));
    }
}

/// <summary>How one test host is wired: groups, refresher control, logs and extra configuration.</summary>
internal sealed record SettingsHostConfig
{
    internal CapturingLoggerProvider? Logs { get; init; }

    internal Func<JsonElement, CancellationToken, ValueTask<bool>>? Check { get; init; }

    internal bool? Listen { get; init; }

    internal TimeSpan? PollInterval { get; init; }

    internal Dictionary<string, string?>? Extra { get; init; }

    internal bool TenantSurface { get; init; }

    internal bool OtherGroup { get; init; }

    internal Action<IServiceCollection>? Services { get; init; }
}

/// <summary>
/// One private migrated database of a test, every host built on it, and every HTTP client the test used.
/// Owning the fixture here keeps the database dropped only after every host has stopped.
/// </summary>
internal sealed class SettingsWorld : IAsyncDisposable
{
    private static readonly string Today = DateOnly
        .FromDateTime(DateTimeOffset.UtcNow.UtcDateTime)
        .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private readonly List<OperatorHttpTestHost> _hosts = [];
    private readonly List<HttpClient> _clients = [];

    private SettingsWorld(DatabaseFixture database) => Database = database;

    internal DatabaseFixture Database { get; }

    internal static async Task<SettingsWorld> CreateAsync(DatabaseFixture fixture) =>
        new(await fixture.CreateDedicatedAsync(TestContext.Current.CancellationToken));

    internal OperatorHttpTestHost NewHost(SettingsHostConfig? configuration = null)
    {
        configuration ??= new SettingsHostConfig();
        var host = new OperatorHttpTestHost(
            Database,
            extraConfiguration: configuration.Extra,
            assuranceCheckedOn: Today,
            tenantSurface: configuration.TenantSurface,
            clockStart: DateTimeOffset.UtcNow,
            configureServices: services => Configure(services, configuration));
        _hosts.Add(host);
        return host;
    }

    internal async Task<SettingsActor> SignInOperatorAsync(
        OperatorHttpTestHost host, string? subject = null)
    {
        var chosen = subject ?? "settings-op-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await OperatorHttpSupportHelpers.SignInOperatorAsync(host, chosen);
        _clients.Add(client);
        return new SettingsActor(host, client, signed, chosen);
    }

    internal async Task<(HttpClient Client, TenantSession Session)> SignInTenantAsync(OperatorHttpTestHost host)
    {
        var client = host.CreateTenantClient();
        _clients.Add(client);
        var orgId = await OperatorHttpSupportHelpers.SeedOrgAsync(host, "settings");
        var projectId = await OperatorHttpSupportHelpers.SeedProjectAsync(host, orgId, "settings-project");
        var session = await host.SignInMemberAsync(client, orgId, projectId);
        return (client, session);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients)
        {
            client.Dispose();
        }

        foreach (var host in _hosts)
        {
            host.Dispose();
        }

        await Database.DisposeAsync();
    }

    private static void Configure(IServiceCollection services, SettingsHostConfig configuration)
    {
        if (configuration.Listen is not null || configuration.PollInterval is not null)
        {
            services.Configure<PlatformSettingsRefreshOptions>(options =>
            {
                if (configuration.Listen is { } listen)
                {
                    options.Listen = listen;
                }

                if (configuration.PollInterval is { } poll)
                {
                    options.PollInterval = poll;
                }
            });
        }

        services.AddPlatformSettingsGroup(
            provider => PlatformSettingsGroups.Declare(provider, PlatformSettingsGroups.Default, configuration.Check));
        if (configuration.OtherGroup)
        {
            services.AddPlatformSettingsGroup(
                provider => PlatformSettingsGroups.Declare(provider, PlatformSettingsGroups.Other));
        }

        if (configuration.Logs is { } logs)
        {
            services.AddLogging(logging => logging.AddProvider(logs));
            services.Configure<LoggerFilterOptions>(options => options.MinLevel = LogLevel.Trace);
        }

        configuration.Services?.Invoke(services);
    }
}
