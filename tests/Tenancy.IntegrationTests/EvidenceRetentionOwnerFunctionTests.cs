using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The two owner functions pin <c>search_path</c>, are security definer, grant EXECUTE to the sweep role
/// alone, and append one <c>platform_sweep_audit</c> row per call.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EvidenceRetentionOwnerFunctionTests(PostgresTenancyFixture fixture, SeaweedFsStore store)
    : IClassFixture<SeaweedFsStore>
{
    private const string OrgIdsSignature = "evidgate.artifact_sweep_org_ids(uuid,integer)";

    private const string PurgeSignature =
        "evidgate.purge_artifact_metadata(uuid,integer,timestamptz,integer,boolean)";

    private readonly PostgresTenancyFixture _fixture = fixture;

    private readonly SeaweedFsStore _store = store;

    [Fact]
    public async Task OwnerFunctions_PinSearchPath_AreSecurityDefiner_AndOnlyTheSweepRoleCanExecute()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);

        var settings = await world.CatalogLinesAsync(
            """
            select unnest(coalesce(p.proconfig, array[]::text[]))
              from pg_proc p
              join pg_namespace n on n.oid = p.pronamespace
             where n.nspname = 'evidgate'
               and p.proname in ('artifact_sweep_org_ids', 'purge_artifact_metadata')
            """);
        settings.Count.ShouldBe(2, "both owner functions pin search_path");
        foreach (var setting in settings)
        {
            setting.ShouldStartWith("search_path=");
            setting["search_path=".Length..].Trim('"', '\'').ShouldBeEmpty(
                "search_path is pinned to the empty string");
        }

        (await _fixture.ScalarAsync<bool>(
            world.Database,
            """
            select bool_and(p.prosecdef)
              from pg_proc p
              join pg_namespace n on n.oid = p.pronamespace
             where n.nspname = 'evidgate'
               and p.proname in ('artifact_sweep_org_ids', 'purge_artifact_metadata')
            """)).ShouldBeTrue("both are security definer");

        (await _fixture.ScalarAsync<bool>(
            world.Database,
            $"select has_function_privilege('evidgate_worker_sched', '{OrgIdsSignature}', 'execute')"))
            .ShouldBeTrue();
        (await _fixture.ScalarAsync<bool>(
            world.Database,
            $"select has_function_privilege('evidgate_worker_sched', '{PurgeSignature}', 'execute')"))
            .ShouldBeTrue();
        (await _fixture.ScalarAsync<bool>(
            world.Database,
            $"select has_function_privilege('evidgate_app', '{OrgIdsSignature}', 'execute')"))
            .ShouldBeFalse();
        (await _fixture.ScalarAsync<bool>(
            world.Database,
            $"select has_function_privilege('evidgate_app', '{PurgeSignature}', 'execute')"))
            .ShouldBeFalse();
    }

    [Fact]
    public async Task AppRole_CallingAnOwnerFunction_IsRefused()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        await using var connection = await world.AppDataSource.OpenConnectionAsync(
            TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"select * from evidgate.purge_artifact_metadata('{tenant.Org:D}', 90, now(), 10, true)";

        var error = await Should.ThrowAsync<PostgresException>(() => command.ExecuteReaderAsync(TestContext.Current.CancellationToken));

        error.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task AppRole_HoldsNoDeleteOnArtifactOrMaskingEvent()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var token = TestContext.Current.CancellationToken;
        foreach (var table in new[] { "public.artifact", "public.masking_event" })
        {
            (await _fixture.ScalarAsync<bool>(
                world.Database,
                $"select has_table_privilege('evidgate_app', '{table}', 'DELETE')"))
                .ShouldBeFalse($"the app role holds no DELETE on {table}");
        }

        await using var connection = await world.AppDataSource.OpenConnectionAsync(token);
        foreach (var table in new[] { "public.artifact", "public.masking_event" })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"delete from {table} where org_id = '{Guid.CreateVersion7():D}'";
            var error = await Should.ThrowAsync<PostgresException>(
                () => command.ExecuteNonQueryAsync(token));
            error.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        }
    }

    [Fact]
    public async Task EachOwnerFunctionCall_WritesOnePlatformSweepAuditRow()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var asOf = DateTimeOffset.UtcNow;
        await world.SeedArtifactAsync(
            tenant,
            new ArtifactSeed
            {
                State = "deleted",
                CreatedAt = asOf.AddDays(-120),
                StoreObject = false,
            },
            asOf);
        var store = new ArtifactSweepStore(world.SweepDataSource());

        await store.ListOrgsAsync(null, 200, TestContext.Current.CancellationToken);
        await store.ListOrgsAsync(null, 200, TestContext.Current.CancellationToken);
        await store.PurgeMetadataAsync(
            tenant.Org, 90, asOf, 500, dryRun: false, TestContext.Current.CancellationToken);
        await store.PurgeMetadataAsync(
            tenant.Org, 90, asOf, 500, dryRun: true, TestContext.Current.CancellationToken);

        (await world.CatalogLinesAsync(
            """
            select action || '|' || actor || '|' || removed || '|' || batch_limit
              from public.platform_sweep_audit
             order by created_at, id
            """)).ShouldBe(
            [
                "artifact.sweep_tenants|evidgate_worker_sched|1|200",
                "artifact.sweep_tenants|evidgate_worker_sched|1|200",
                "artifact.metadata_purge|evidgate_worker_sched|1|500",
                "artifact.metadata_purge|evidgate_worker_sched|0|500",
            ],
            ignoreOrder: true,
            customMessage: "every owner-function call appends exactly one audit row");
    }
}
