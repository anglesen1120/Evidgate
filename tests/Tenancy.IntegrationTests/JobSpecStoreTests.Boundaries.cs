using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Refusals and boundaries: another organization's run, another project's revisions, an abbreviated run commit, the
/// 64 KiB cap, statement counts on refusal, the indexed lookup, a too-deep stored document and the column-scoped
/// insert grant.
/// </summary>
public sealed partial class JobSpecStoreTests
{
    [Fact]
    public async Task ForeignOrgRun_RefusedAsNotFound_NoRow_AndForeignScopeStoresItsOwn()
    {
        await using var world = await StartAsync();
        var foreignRun = await world.SeedRunAsync(
            world.ForeignOrg, world.ForeignProject, world.ForeignSuiteRevision, world.ForeignEnvironmentRevision);
        var foreignSpec = JobSpecSamples.Valid(foreignRun, world.ForeignSuiteRevision, world.ForeignEnvironmentRevision);
        var unknownRun = Guid.CreateVersion7();
        var unknownSpec = JobSpecSamples.Valid(unknownRun, world.SuiteRevision, world.EnvironmentRevision);

        var foreign = await world.WriteAsync(foreignRun, foreignSpec);
        var unknown = await world.WriteAsync(unknownRun, unknownSpec);

        foreign.IsSuccess.ShouldBeFalse();
        foreign.Error!.Code.ShouldBe("not_found");
        foreign.Error.Status.ShouldBe(404);
        unknown.IsSuccess.ShouldBeFalse();
        unknown.Error!.Code.ShouldBe(foreign.Error.Code);
        unknown.Error.Message.ShouldBe(foreign.Error.Message);
        (await world.CountAsync()).ShouldBe(0);
        (await world.CountAsync(world.ForeignOrg)).ShouldBe(0);

        var own = await world.WriteAsync(foreignRun, foreignSpec, world.ForeignOrg);
        own.IsSuccess.ShouldBeTrue(own.Error?.Message);
        (await world.CountAsync()).ShouldBe(0);
        (await world.CountAsync(world.ForeignOrg)).ShouldBe(1);
    }

    [Fact]
    public async Task AnotherProjectSuiteRevision_AndForeignRevisions_RefusedAsMismatch_NoRow()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var spec = JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision);

        await AssertRefusedAsync(
            world, runId, spec with { SuiteRevisionId = world.SiblingSuiteRevision },
            "/suite_revision_id", JobSpecRules.SuiteRevisionMismatch);
        await AssertRefusedAsync(
            world, runId, spec with { SuiteRevisionId = world.ForeignSuiteRevision },
            "/suite_revision_id", JobSpecRules.SuiteRevisionMismatch);
        await AssertRefusedAsync(
            world, runId, spec with { EnvironmentRevisionId = world.ForeignEnvironmentRevision },
            "/environment_revision_id", JobSpecRules.EnvironmentRevisionMismatch);

        (await world.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task AbbreviatedRunTestCommit_RefusesEveryDocument_NoRow()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision, testCommit: "0123456");
        var spec = JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision);

        await AssertRefusedAsync(world, runId, spec, "/commit", JobSpecRules.CommitMismatch);

        var abbreviated = await world.WriteAsync(runId, spec with { Commit = "0123456" });
        abbreviated.IsSuccess.ShouldBeFalse();
        abbreviated.Error!.Code.ShouldBe(JobSpecRules.InvalidCode);
        abbreviated.Error.Status.ShouldBe(422);
        abbreviated.Error.Details!.ShouldContain(detail => detail.Path == "/commit" && detail.Reason.Length > 0);
        (await world.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task OversizeCanonicalDocument_RefusedBodyTooLarge_NoRow()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var baseSpec = JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision);
        var selectors = Enumerable.Range(0, 200)
            .Select(index => $"tests/{index:D3}/" + new string('a', 430) + ".spec.ts")
            .ToArray();
        var oversize = baseSpec with
        {
            Execute = [new JobSpecStep<RunTestsParams>("run_tests", new RunTestsParams(selectors))],
        };
        JobSpecCodec.Canonicalize(oversize).Length.ShouldBeGreaterThan(65536);

        var result = await world.WriteAsync(runId, oversize);

        result.IsSuccess.ShouldBeFalse();
        result.Error!.Code.ShouldBe(JobSpecRules.InvalidCode);
        result.Error.Status.ShouldBe(422);
        result.Error.Details!.ShouldContain(detail => detail.Path == string.Empty && detail.Reason == "body_too_large");
        (await world.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task RefusalsBeforeTheStore_RunNoStatement_AndUnknownRunRunsOnlyItsLookup()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var spec = JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision);
        await using var scope = await ContractScope.BeginAsync(world.Api, world.Org);
        var writer = scope.Resolve<IJobSpecWriter>();
        var token = TestContext.Current.CancellationToken;

        world.Api.Statements.Clear();
        var schemaRefused = await writer.WriteAsync(
            runId, spec with { Engine = new JobSpecEngine("playwright", "latest", JobSpecSamples.EngineDigest) }, token);
        schemaRefused.IsSuccess.ShouldBeFalse();
        world.Api.Statements.Snapshot().Count.ShouldBe(0);

        world.Api.Statements.Clear();
        var namespaceRefused = await writer.WriteAsync(
            runId, spec with { RunNamespace = JobSpec.NamespaceOf(Guid.CreateVersion7()) }, token);
        namespaceRefused.IsSuccess.ShouldBeFalse();
        world.Api.Statements.Snapshot().Count.ShouldBe(0);

        world.Api.Statements.Clear();
        var unknownRun = Guid.CreateVersion7();
        var unknownRefused = await writer.WriteAsync(
            unknownRun, JobSpecSamples.Valid(unknownRun, world.SuiteRevision, world.EnvironmentRevision), token);
        unknownRefused.IsSuccess.ShouldBeFalse();
        unknownRefused.Error!.Code.ShouldBe("not_found");
        world.Api.Statements.Snapshot().Count.ShouldBe(1);

        await scope.CommitAsync();
    }

    [Fact]
    public async Task ReadQuery_MatchesItsHashIndex()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        await using var connection = await _fixture.OpenSuperuserAsync(world.Database);
        // On a nearly empty table any index is as good as another: rows of one run make the hash key the real choice.
        await using (var seed = connection.CreateCommand())
        {
            seed.CommandText = """
                insert into public.job_spec (id, org_id, run_id, job_spec_hash, spec)
                select gen_random_uuid(), @org_id, @run_id,
                       'sha256:' || encode(sha256(convert_to(n::text, 'UTF8')), 'hex'), '{}'::jsonb
                  from generate_series(1, 2000) as n;
                analyze public.job_spec;
                """;
            seed.Parameters.AddWithValue("org_id", world.Org);
            seed.Parameters.AddWithValue("run_id", runId);
            await seed.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using (var setting = connection.CreateCommand())
        {
            setting.CommandText = "set enable_seqscan = off";
            await setting.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var command = connection.CreateCommand();
        command.CommandText = "explain (format text) " + JobSpecSql.SelectStored;
        command.Parameters.AddWithValue("org_id", world.Org);
        command.Parameters.AddWithValue("job_spec_hash", JobSpecSamples.FreshHash());
        var plan = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            plan.Add(reader.GetString(0));
        }

        var text = string.Join("\n", plan);
        text.ShouldContain("Index Scan");
        text.ShouldContain("job_spec_hash_key");
    }

    [Fact]
    public async Task DeeplyNestedTamperedDocument_ReadFailsClosedAsCorrupt()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var written = await world.WriteAsync(runId, JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision));
        written.IsSuccess.ShouldBeTrue(written.Error?.Message);
        var nested = "{\"nested\":" + new string('[', 80) + "null" + new string(']', 80) + "}";
        await world.MutateOwnerAsync(
            "update public.job_spec set spec = @spec::jsonb where job_spec_hash = @hash",
            ("spec", nested),
            ("hash", written.Value));

        var read = await world.ReadAsync(written.Value);

        read.IsSuccess.ShouldBeFalse();
        read.Error!.Code.ShouldBe(JobSpecRules.CorruptCode);
        read.Error.Status.ShouldBe(500);
    }

    [Fact]
    public async Task AppRoleCannotBackdate_ExplicitCreatedAtInsertRefused()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        await using var app = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org);
        var error = await app.CaptureErrorAsync(
            "insert into public.job_spec (id, org_id, run_id, job_spec_hash, spec, created_at) "
                + "values (@id, @org_id, @run_id, @hash, '{}'::jsonb, now() - interval '1 day')",
            ("id", Guid.CreateVersion7()),
            ("org_id", world.Org),
            ("run_id", runId),
            ("hash", JobSpecSamples.FreshHash()));
        error.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
    }
}
