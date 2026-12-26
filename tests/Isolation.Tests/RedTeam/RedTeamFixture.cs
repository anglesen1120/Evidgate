using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Evidgate.Testing;
using Isolation.Tests.Api;
using Npgsql;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>
/// The red-team world: two mirrored organizations behind the production API host with real object storage.
/// Probes act as <see cref="Attacker"/> (or its sibling project) and no probe may write a row of
/// <see cref="VictimOrg"/>. Each attack area seeds its extra rows in its own <c>Seed*Async</c> part.
/// </summary>
public partial class RedTeamFixture : IAsyncLifetime
{
    /// <summary>The report content host.</summary>
    public const string ContentHost = "reports.viewer-content.test";

    /// <summary>The application origin the viewer hosts accept.</summary>
    public const string AppHost = "app.evidgate.test";

    /// <summary>The trace viewer base host; one artifact is served under <c>{id:N}.</c> of it.</summary>
    public const string TraceBaseHost = "traces.viewer-content.test";

    private readonly PostgresIsolationFixture _postgres = new() { PoolConnections = true };
    private string? _database;
    private IsolationApiFactory? _factory;
    private IsolationWorld? _world;
    private IReadOnlyDictionary<string, string?>? _apiSettings;
    private Victim? _victim;
    private Victim? _sibling;
    private string? _victimSnapshot;

    /// <summary>The bucket every host of this world stores objects in.</summary>
    public SeaweedFsStore Store { get; } = new();

    /// <summary>The settings added to the API host, for a test that builds a second host.</summary>
    public IReadOnlyDictionary<string, string?> ApiSettings => _apiSettings ?? throw NotStarted();

    /// <summary>The API host.</summary>
    public IsolationApiFactory Factory => _factory ?? throw NotStarted();

    /// <summary>Both seeded organizations.</summary>
    public IsolationWorld World => _world ?? throw NotStarted();

    /// <summary>The organization the probes act as.</summary>
    public IsolationOrg Attacker => World.Acme;

    /// <summary>The organization under attack.</summary>
    public IsolationOrg VictimOrg => World.Acme2;

    /// <summary>The attacker's <c>web</c> project.</summary>
    public IsolationProject HomeProject => Attacker.Projects[0];

    /// <summary>The attacker's <c>api</c> project: the target of a <see cref="HomeProject"/> token.</summary>
    public IsolationProject SiblingProject => Attacker.Projects[1];

    /// <summary>The victim's <c>web</c> project.</summary>
    public IsolationProject VictimProject => VictimOrg.Projects[0];

    /// <summary>What must never reach the attacker org.</summary>
    public Victim Victim => _victim ?? throw NotStarted();

    /// <summary>What must never reach a credential of <see cref="HomeProject"/>.</summary>
    public Victim Sibling => _sibling ?? throw NotStarted();

    /// <summary>The victim org's row fingerprint right after seeding.</summary>
    public string VictimSnapshot
    {
        get => _victimSnapshot ?? throw NotStarted();
        internal set => _victimSnapshot = value;
    }

    /// <summary>Owner-role connection string.</summary>
    public string OwnerConnectionString => _postgres.OwnerConnectionString(Database);

    /// <summary>The API's own login (<c>evidgate_app</c>).</summary>
    public string AppConnectionString => _postgres.AppConnectionString(Database);

    /// <summary>The queue worker's login (<c>evidgate_worker</c>).</summary>
    public string WorkerConnectionString => _postgres.WorkerConnectionString(Database);

    /// <summary>The worker scheduler's login (<c>evidgate_worker_sched</c>).</summary>
    public string SchedulerConnectionString => _postgres.WorkerSchedulerConnectionString(Database);

    /// <summary>The operator login (<c>evidgate_operator</c>).</summary>
    public string OperatorConnectionString => _postgres.OperatorConnectionString(Database);

    private string Database => _database ?? throw NotStarted();

    /// <summary>A superuser connection, for arranging and asserting past row security.</summary>
    public Task<NpgsqlConnection> OpenSuperuserAsync() => _postgres.OpenSuperuserAsync(Database);

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        try
        {
            await StartHostAsync(cancellationToken).ConfigureAwait(false);
            await SeedAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync().ConfigureAwait(false);
            _factory = null;
        }

        await Store.DisposeAsync().ConfigureAwait(false);
        await _postgres.DisposeAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    /// <summary>A client signed in as the attacker org's founder, naming that org.</summary>
    public HttpClient AttackerClient() => Factory.MemberClient(Attacker.Admin, Attacker.Id);

    /// <summary>
    /// Requests an absolute viewer URL (report or trace host) from the in-memory server, with no credential
    /// beyond what the URL carries.
    /// </summary>
    public async Task<HttpResponseMessage> OpenViewAsync(Uri view, string? origin = null)
    {
        ArgumentNullException.ThrowIfNull(view);

        using var request = new HttpRequestMessage(HttpMethod.Get, view.PathAndQuery);
        request.Headers.Host = view.Authority;
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        using var client = Factory.AnonymousClient();
        return await client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends one request that must answer <paramref name="expected"/> (an arrange step or a positive control);
    /// a write carries a fresh <c>Idempotency-Key</c>. Returns the JSON body, or <c>default</c> when empty.
    /// </summary>
    public static async Task<JsonElement> SendJsonAsync(
        HttpClient client, HttpMethod method, string url, object? body, HttpStatusCode expected)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(method);

        var cancellationToken = TestContext.Current.CancellationToken;
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        }

        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != expected)
        {
            throw new InvalidOperationException(
                $"{method} {url} answered {(int)response.StatusCode}, not {(int)expected}: {text}");
        }

        if (text.Length == 0)
        {
            return default;
        }

        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    /// <summary>The victim org's row fingerprint now.</summary>
    public async Task<string> SnapshotVictimAsync()
    {
        await using var db = await OpenSuperuserAsync().ConfigureAwait(false);
        return await OrgSnapshot.TakeAsync(db, VictimOrg.Id, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs after every seeding part and before the victim snapshot.</summary>
    protected virtual Task SettleAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task StartHostAsync(CancellationToken cancellationToken)
    {
        await _postgres.InitializeAsync().ConfigureAwait(false);
        _database = await _postgres.CreateDatabaseAsync().ConfigureAwait(false);
        await IsolationApiFactory.AssertHostRoleAsync(AppConnectionString, cancellationToken).ConfigureAwait(false);
        await Store.InitializeAsync().ConfigureAwait(false);

        var settings = Store.Configuration();
        settings["EVIDGATE:Viewer:ContentOrigin"] = "https://" + ContentHost;
        settings["EVIDGATE:Viewer:AppOrigin"] = "https://" + AppHost;
        settings["EVIDGATE:Viewer:TraceOrigin"] = "https://" + TraceBaseHost;
        settings["EVIDGATE:VIEWER:KEY"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        _apiSettings = settings;
        _factory = new IsolationApiFactory(AppConnectionString, settings);

        using var client = _factory.AnonymousClient();
        _world = await IsolationWorld.SeedAsync(client, _factory.Services, OwnerConnectionString, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task SeedAsync(CancellationToken cancellationToken)
    {
        await using var db = await OpenSuperuserAsync().ConfigureAwait(false);

        // Read before the seeding parts run, so an attacker row that one of them forges to name a victim id
        // cannot strike that id out of the oracle.
        var attackerUuids = await Victim.UuidsOfOrgAsync(db, Attacker.Id, cancellationToken).ConfigureAwait(false);
        var homeUuids = await Victim.UuidsOfProjectAsync(db, Attacker.Id, HomeProject.Id, cancellationToken)
            .ConfigureAwait(false);
        homeUuids.UnionWith(await Victim.UuidsOfOrgLevelAsync(db, Attacker.Id, cancellationToken).ConfigureAwait(false));

        await SeedArtifactsAsync(db, cancellationToken).ConfigureAwait(false);
        await SeedCanariesAsync(db, cancellationToken).ConfigureAwait(false);
        await SeedListsAsync(cancellationToken).ConfigureAwait(false);
        await SeedDefinersAsync(cancellationToken).ConfigureAwait(false);
        await SeedFilesAsync(cancellationToken).ConfigureAwait(false);
        await SeedMachinesAsync(cancellationToken).ConfigureAwait(false);
        await SeedBackgroundAsync(cancellationToken).ConfigureAwait(false);
        await SettleAsync(cancellationToken).ConfigureAwait(false);

        VictimSnapshot = await SnapshotVictimAsync().ConfigureAwait(false);
        await BuildOraclesAsync(db, attackerUuids, homeUuids, cancellationToken).ConfigureAwait(false);
    }

    private async Task BuildOraclesAsync(
        NpgsqlConnection db, HashSet<Guid> attackerUuids, HashSet<Guid> homeUuids, CancellationToken cancellationToken)
    {
        var platform = await Victim.PlatformIdsAsync(db, cancellationToken).ConfigureAwait(false);
        // Every signed address names the run's bucket, whose uuid belongs to no organization.
        platform.UnionWith(Victim.UuidsIn(Store.BucketName));
        attackerUuids.UnionWith(platform);
        homeUuids.UnionWith(platform);

        var theirs = await Victim.UuidsOfOrgAsync(db, VictimOrg.Id, cancellationToken).ConfigureAwait(false);
        theirs.ExceptWith(attackerUuids);
        _victim = new Victim(theirs, [Canary.Token, VictimOrg.Slug]);

        var sibling = await Victim.UuidsOfProjectAsync(db, Attacker.Id, SiblingProject.Id, cancellationToken)
            .ConfigureAwait(false);
        sibling.ExceptWith(homeUuids);
        _sibling = new Victim(sibling, []);

        // A subtraction that ate the ids under attack would make every later probe pass for nothing.
        _victim.Require(VictimOrg.Id, VictimProject.Id, VictimProject.RunIds[0], VictimFiles.Report.Id, Canary.ProjectId);
        _sibling.Require(SiblingProject.Id, SiblingProject.RunIds[0], SiblingProject.CaseIds[0]);
    }

    private static InvalidOperationException NotStarted() => new("the red-team fixture has not been initialised");
}
