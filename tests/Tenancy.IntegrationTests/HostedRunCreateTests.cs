using System.Net;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.Modules.Orchestrator.Domain;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Acceptance row 1: an admitted hosted run request through the real API host on PostgreSQL writes exactly one
/// request, one run, one hosted job and one jobspec.v2 document, and replays idempotently.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedRunCreateTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private static readonly Lazy<ContractSchemaSet> Schemas =
        new(() => ContractSchemaSet.Load(Path.Combine(RlsExceptionFile.RepositoryRoot, "contracts")));

    [Fact]
    public async Task HostedRun_ValidRequest_WritesRequestRunHostedJobAndValidDocument()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);

        var answer = await hosted.CreateAsync();

        answer.Status.ShouldBe(HttpStatusCode.Created, answer.Body.GetRawText());
        answer.Text("state").ShouldBe("queued");
        var requestId = answer.Id("request_id");
        var runId = answer.Id("run_id");
        var jobId = await hosted.Fixture.ScalarAsync<Guid>(
            hosted.Database, $"select id from public.job where org_id = '{hosted.Org:D}' and run_id = '{runId:D}'");
        var document = await AssertDocumentAsync(hosted, runId, jobId);
        await AssertRowsAsync(hosted, requestId, runId, jobId);
        await AssertRunAndJobAsync(hosted, runId, jobId);
        document.Dispose();
    }

    private static async Task<JsonDocument> AssertDocumentAsync(HostedRunWorld hosted, Guid runId, Guid jobId)
    {
        var stored = await hosted.Fixture.ScalarAsync<string>(
            hosted.Database, $"select spec::text from public.job_spec where org_id = '{hosted.Org:D}'");
        var canonical = JobSpecCodec.Canonicalize(stored);
        JobSpecCodec.Hash(canonical).ShouldBe(
            await hosted.Fixture.ScalarAsync<string>(
                hosted.Database, $"select job_spec_hash from public.job_spec where org_id = '{hosted.Org:D}'"));
        JobSpecCodec.Hash(canonical).ShouldBe(
            await hosted.Fixture.ScalarAsync<string>(
                hosted.Database, $"select job_spec_hash from public.job where org_id = '{hosted.Org:D}' and id = '{jobId:D}'"));
        Schemas.Value.Validate(JobSpecCodec.HostedSchemaKey, canonical).IsValid.ShouldBeTrue();

        var document = JsonDocument.Parse(stored);
        var root = document.RootElement;
        root.GetProperty("schema_version").GetInt32().ShouldBe(2);
        root.GetProperty("run_namespace").GetString().ShouldBe("run-" + runId.ToString("N"));
        root.GetProperty("side_effecting").GetBoolean().ShouldBeTrue();
        var source = root.GetProperty("source");
        source.GetProperty("kind").GetString().ShouldBe("script_revision");
        source.GetProperty("script_revision_id").GetGuid().ShouldBe(hosted.RevisionId);
        source.GetProperty("sha256").GetString().ShouldBe(hosted.Script.Hash);
        root.GetProperty("allowed_origins").EnumerateArray().Select(item => item.GetString())
            .ShouldBe([HostedRunWorld.Origin]);
        root.GetProperty("start_origin").GetString().ShouldBe(HostedRunWorld.Origin);
        root.GetProperty("suite_revision_id").GetGuid().ShouldBe(hosted.World.SuiteRevision);
        root.GetProperty("environment_revision_id").GetGuid().ShouldBe(hosted.World.EnvironmentRevision);
        root.GetProperty("app_digest").GetString().ShouldBe(JobSpecSamples.AppDigest);
        root.GetProperty("image_digest").GetString().ShouldBe(HostedRunWorld.ImageDigest);
        root.GetProperty("queue_timeout_s").GetInt32().ShouldBe(900);
        root.GetProperty("execution_timeout_s").GetInt32().ShouldBe(900);
        var limits = root.GetProperty("limits");
        limits.GetProperty("cpu_count").GetInt32().ShouldBe(2);
        limits.GetProperty("memory_mb").GetInt32().ShouldBe(2048);
        limits.GetProperty("max_processes").GetInt32().ShouldBe(512);
        limits.GetProperty("disk_mb").GetInt32().ShouldBe(1024);
        limits.GetProperty("wall_clock_s").GetInt32().ShouldBe(900);
        return document;
    }

    private static async Task AssertRowsAsync(HostedRunWorld hosted, Guid requestId, Guid runId, Guid jobId)
    {
        (await hosted.Fixture.ScalarAsync<long>(
            hosted.Database,
            $"select count(*) from public.hosted_run_request where org_id = '{hosted.Org:D}'")).ShouldBe(1);
        (await hosted.Fixture.ScalarAsync<Guid>(
            hosted.Database,
            $"select id from public.hosted_run_request where org_id = '{hosted.Org:D}'")).ShouldBe(requestId);
        (await hosted.Fixture.ScalarAsync<long>(
            hosted.Database,
            $"select count(*) from public.planned_execution where org_id = '{hosted.Org:D}'")).ShouldBe(1);
        (await hosted.Fixture.ScalarAsync<Guid>(
            hosted.Database,
            $"select case_revision_id from public.planned_execution where org_id = '{hosted.Org:D}'"))
            .ShouldBe(hosted.World.Cases[0]);
        (await hosted.Fixture.ScalarAsync<long>(
            hosted.Database,
            $"select count(*) from public.producer_slot where org_id = '{hosted.Org:D}'")).ShouldBe(1);
        (await hosted.Fixture.ScalarAsync<string>(
            hosted.Database,
            $"select producer_id from public.producer_slot where org_id = '{hosted.Org:D}'"))
            .ShouldBe($"hosted:{jobId:D}");
        (await hosted.Fixture.ScalarAsync<long>(
            hosted.Database,
            $"select count(*) from public.script_run_pin where org_id = '{hosted.Org:D}'")).ShouldBe(1);
        (await hosted.Fixture.ScalarAsync<long>(
            hosted.Database,
            $"select count(*) from public.script_run_pending where org_id = '{hosted.Org:D}'")).ShouldBe(1);
        (await hosted.Fixture.ScalarAsync<long>(
            hosted.Database,
            $"select count(*) from public.outbox where org_id = '{hosted.Org:D}' "
            + "and task_type = 'orchestrator.run.created'")).ShouldBe(1);
        (await hosted.Fixture.ScalarAsync<long>(
            hosted.Database,
            $"select count(*) from public.audit_log where org_id = '{hosted.Org:D}' and action = 'hosted_run.create'"))
            .ShouldBe(1);
        (await hosted.Fixture.ScalarAsync<long>(
            hosted.Database,
            $"select count(*) from public.job where org_id = '{hosted.Org:D}'")).ShouldBe(1);
        (await hosted.Fixture.ScalarAsync<long>(
            hosted.Database,
            $"select count(*) from public.job_spec where org_id = '{hosted.Org:D}'")).ShouldBe(1);
        (await hosted.Fixture.ScalarAsync<long>(
            hosted.Database,
            $"select count(*) from public.run where org_id = '{hosted.Org:D}'")).ShouldBe(1);
    }

    private static async Task AssertRunAndJobAsync(HostedRunWorld hosted, Guid runId, Guid jobId)
    {
        var run = await hosted.Fixture.ScalarAsync<string>(
            hosted.Database,
            $"select origin || '|' || test_commit || '|' || state from public.run where id = '{runId:D}'");
        run.ShouldBe($"hosted|{hosted.Script.Hash}|queued");
        var job = await hosted.Fixture.ScalarAsync<string>(
            hosted.Database,
            $"select executor || '|' || coalesce(pool_id::text, 'null') || '|' || shard_id || '|' || "
            + $"side_effecting::text || '|' || attempt_count::text || '|' || state from public.job where id = '{jobId:D}'");
        job.ShouldBe("hosted|null|shard-1|true|1|queued");
        (await hosted.Fixture.ScalarAsync<bool>(
            hosted.Database,
            $"select j.queue_timeout_at <= r.collection_deadline_at from public.job j "
            + $"join public.run r on r.org_id = j.org_id and r.id = j.run_id where j.id = '{jobId:D}'"))
            .ShouldBeTrue();
        var detail = await hosted.Client.SendAsync(HttpMethod.Get, $"/v1/runs/{runId:D}", hosted.Admin);
        detail.Status.ShouldBe(HttpStatusCode.OK, detail.ErrorMessage);
        detail.Body.GetProperty("hosted_request").GetProperty("state").GetString().ShouldBe("queued");
    }

    [Fact]
    public async Task HostedRun_SameKeySameBody_ReplaysSameIds_AndOtherBodyConflicts()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var key = NewKey();
        var first = await hosted.CreateAsync(key);
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);

        var replay = await hosted.CreateAsync(key);
        replay.Status.ShouldBe(HttpStatusCode.Created, replay.ErrorMessage);
        replay.Id("request_id").ShouldBe(first.Id("request_id"));
        replay.Id("run_id").ShouldBe(first.Id("run_id"));

        var other = hosted.Body();
        other["content_hash"] = hosted.Script.Hash;
        other["origin_id"] = Guid.CreateVersion7().ToString();
        var conflict = await HostedRunWorld.PostAsync(hosted, other, key);
        conflict.Status.ShouldBe(HttpStatusCode.Conflict);
        conflict.ErrorCode.ShouldBe("idempotency_conflict");

        (await hosted.Fixture.ScalarAsync<long>(
            hosted.Database, $"select count(*) from public.run where org_id = '{hosted.Org:D}'")).ShouldBe(1);
        (await hosted.Fixture.ScalarAsync<long>(
            hosted.Database, $"select count(*) from public.job where org_id = '{hosted.Org:D}'")).ShouldBe(1);
    }

    [Fact]
    public async Task HostedRun_TwentyParallelIdenticalRequests_CreateOneRunRequestJobAndSpec()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var key = NewKey();
        var answers = await Task.WhenAll(
            Enumerable.Range(0, 20).Select(_ => HostedRunWorld.PostAsync(hosted, hosted.Body(), key)));

        foreach (var answer in answers)
        {
            answer.Status.ShouldBeOneOf(HttpStatusCode.Created, HttpStatusCode.Conflict);
        }

        var created = answers.Where(answer => answer.Status == HttpStatusCode.Created).ToList();
        created.Count.ShouldBeGreaterThan(0);
        created.Select(answer => answer.Id("run_id")).Distinct().ShouldHaveSingleItem();
        created.Select(answer => answer.Id("request_id")).Distinct().ShouldHaveSingleItem();
        foreach (var (name, sql) in HostedRunWorld.RowQueries())
        {
            var expected = name is "run" or "job" or "job_spec" or "hosted_run_request" ? 1 : 0;
            if (name is "planned_execution" or "producer_slot" or "script_run_pin" or "script_run_pending" or "outbox" or "audit")
            {
                expected = 1;
            }

            (await hosted.Fixture.ScalarAsync<long>(hosted.Database, sql)).ShouldBe(expected, name);
        }
    }
}
