using Npgsql;
using Xunit;

namespace Isolation.Tests.Api;

/// <summary>
/// The API isolation suite's world (02.9.1-T1.1): one digest-pinned PostgreSQL 18 container (or the
/// AC5 reused server), one database migrated to head by the real Migrator, the real host over it
/// (<see cref="IsolationApiFactory"/>) and the two-org <see cref="IsolationWorld"/>, built once
/// per collection.
/// </summary>
/// <remarks>
/// The database bootstrap is <see cref="PostgresIsolationFixture"/> itself (container, superuser
/// bootstrap, <c>Evidgate.Migrator</c>, app-role logins), owned by this fixture rather than shared
/// with <see cref="IsolationSuite"/>, so the world's rows never meet another suite's.
/// Nothing resets between test classes: every request of the suite is meant to be refused, and
/// <see cref="SnapshotOrgAsync"/> lets a test prove that no write happened.
/// Setup asserts the host's own connection runs as <c>evidgate_app</c> without <c>rolsuper</c> or
/// <c>rolbypassrls</c> (AC6/§8), so a fixture that swapped in the owner string fails instead of passing green.
/// </remarks>
public sealed class ApiIsolationFixture : IAsyncLifetime
{
    private readonly PostgresIsolationFixture _postgres = new() { PoolConnections = true };
    private string? _database;
    private IsolationApiFactory? _factory;
    private IsolationWorld? _world;
    private bool _disposed;

    /// <summary>The running host.</summary>
    public IsolationApiFactory Factory => _factory ?? throw NotStarted();

    /// <summary>The seeded two-org world.</summary>
    public IsolationWorld World => _world ?? throw NotStarted();

    /// <summary>The running host's root service provider.</summary>
    public IServiceProvider Services => Factory.Services;

    /// <summary>The <c>evidgate_owner</c> connection string (arranging and snapshots only, never an assertion path).</summary>
    public string OwnerConnectionString => _postgres.OwnerConnectionString(_database ?? throw NotStarted());

    /// <summary>The <c>evidgate_app</c> connection string the host runs on.</summary>
    public string AppConnectionString => _postgres.AppConnectionString(_database ?? throw NotStarted());

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        try
        {
            await _postgres.InitializeAsync().ConfigureAwait(false);
            _database = await _postgres.CreateDatabaseAsync().ConfigureAwait(false);
            await IsolationApiFactory.AssertHostRoleAsync(AppConnectionString, TestContext.Current.CancellationToken)
                .ConfigureAwait(false);
            _factory = new IsolationApiFactory(AppConnectionString);

            using var client = _factory.AnonymousClient();
            _world = await IsolationWorld.SeedAsync(client, _factory.Services, OwnerConnectionString, TestContext.Current.CancellationToken)
                .ConfigureAwait(false);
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
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_factory is not null)
        {
            await _factory.DisposeAsync().ConfigureAwait(false);
            _factory = null;
        }

        await _postgres.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// A client authenticated as <paramref name="user"/> (the member stand-in headers) naming
    /// <paramref name="orgId"/> in <c>X-Evidgate-Org</c>. Clients are owned by the factory and
    /// released with it; disposing one early is allowed.
    /// </summary>
    public HttpClient MemberClient(IsolationUser user, Guid orgId) => Factory.MemberClient(user, orgId);

    /// <summary>A client with no credential at all.</summary>
    public HttpClient AnonymousClient() => Factory.AnonymousClient();

    /// <summary>A client presenting <paramref name="ciProducerJwt"/> as <c>Authorization: Bearer</c> (the real authenticator).</summary>
    public HttpClient ServiceClient(string ciProducerJwt) => Factory.ServiceClient(ciProducerJwt);

    /// <summary>A fingerprint of every row <paramref name="orgId"/> owns, read through the owner connection.</summary>
    public async Task<string> SnapshotOrgAsync(Guid orgId)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(OwnerConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await OrgSnapshot.TakeAsync(connection, orgId, cancellationToken).ConfigureAwait(false);
    }

    private static InvalidOperationException NotStarted() =>
        new("the API isolation fixture has not been initialised");
}

/// <summary>
/// Binds <see cref="ApiIsolationFixture"/> to the API isolation test classes (one world per collection).
/// <para>
/// <c>DisableParallelization</c> keeps this collection from overlapping <see cref="IsolationSuite"/>: in the AC5
/// reused-server mode both fixtures reset the cluster-global <c>evidgate_owner</c>/<c>evidgate_app</c> role
/// passwords, so two instances running at once would invalidate each other's logins. The same reason the shared
/// harness collection (<c>tests/Shared/DatabaseFixture.cs</c>) is serialised.
/// </para>
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ApiIsolationSuite : ICollectionFixture<ApiIsolationFixture>
{
    /// <summary>The collection name test classes reference.</summary>
    public const string Name = "api-isolation";
}
