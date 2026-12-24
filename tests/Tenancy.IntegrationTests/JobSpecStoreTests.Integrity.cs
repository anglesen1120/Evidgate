using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The database's own guarantees around the stored document: role privileges, the immutability trigger, the run
/// foreign key, tamper detection on read, conflict on a shared hash, retention functions leaving it alone, and
/// nothing of the document reaching logs, telemetry or audit.
/// </summary>
public sealed partial class JobSpecStoreTests
{
    [Fact]
    public async Task AppRoleUpdateDeleteRefused_OwnerUpdateRefused_OwnerDeleteAllowed()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var written = await world.WriteAsync(runId, JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision));
        written.IsSuccess.ShouldBeTrue(written.Error?.Message);
        var id = await world.JobSpecIdAsync(written.Value);

        await using (var app = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            var error = await app.CaptureErrorAsync("update public.job_spec set spec = '{}'::jsonb where id = @id", ("id", id));
            error.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        }

        await using (var app = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            var error = await app.CaptureErrorAsync("delete from public.job_spec where id = @id", ("id", id));
            error.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        }

        await using (var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database), world.Org))
        {
            var error = await owner.CaptureErrorAsync("update public.job_spec set spec = '{}'::jsonb where id = @id", ("id", id));
            error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
            error.MessageText.ShouldContain("job_spec_immutable");
        }

        await using (var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database), world.Org))
        {
            (await owner.ExecuteAsync("delete from public.job_spec where id = @id", ("id", id))).ShouldBe(1);
            (await owner.ExecuteAsync("delete from public.run where id = @id", ("id", runId))).ShouldBe(1);
            await owner.CommitAsync();
        }

        (await world.CountAsync()).ShouldBe(0);
        (await world.RunExistsAsync(runId)).ShouldBeFalse();
    }

    [Fact]
    public async Task DeletingRunBeforeItsJobSpec_RefusedByForeignKey_ThenBothDelete()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var written = await world.WriteAsync(runId, JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision));
        written.IsSuccess.ShouldBeTrue(written.Error?.Message);

        await using (var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database), world.Org))
        {
            var error = await owner.CaptureErrorAsync("delete from public.run where id = @id", ("id", runId));
            error.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
            error.ConstraintName.ShouldBe("job_spec_run_fk");
        }

        (await world.CountAsync()).ShouldBe(1);
        (await world.RunExistsAsync(runId)).ShouldBeTrue();

        await using (var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database), world.Org))
        {
            (await owner.ExecuteAsync(
                "delete from public.job_spec where job_spec_hash = @hash", ("hash", written.Value))).ShouldBe(1);
            (await owner.ExecuteAsync("delete from public.run where id = @id", ("id", runId))).ShouldBe(1);
            await owner.CommitAsync();
        }

        (await world.CountAsync()).ShouldBe(0);
        (await world.RunExistsAsync(runId)).ShouldBeFalse();
    }

    [Fact]
    public async Task TamperedStoredDocument_ReadAnswersCorruptWithoutEcho()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var written = await world.WriteAsync(runId, JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision));
        written.IsSuccess.ShouldBeTrue(written.Error?.Message);
        await world.MutateOwnerAsync(
            "update public.job_spec set spec = jsonb_set(spec, '{repo}', to_jsonb(@value::text), true) where job_spec_hash = @hash",
            ("value", JobSpecSamples.OtherRepo),
            ("hash", written.Value));

        var read = await world.ReadAsync(written.Value);

        read.IsSuccess.ShouldBeFalse();
        read.Error!.Code.ShouldBe(JobSpecRules.CorruptCode);
        read.Error.Status.ShouldBe(500);
        read.Error.Message.ShouldNotContain(JobSpecSamples.OtherRepo);
    }

    [Fact]
    public async Task AlteredStoredRunId_ReadAnswersCorrupt()
    {
        await using var world = await StartAsync();
        var runA = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var runB = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var written = await world.WriteAsync(runA, JobSpecSamples.Valid(runA, world.SuiteRevision, world.EnvironmentRevision));
        written.IsSuccess.ShouldBeTrue(written.Error?.Message);
        await world.MutateOwnerAsync(
            "update public.job_spec set run_id = @run_id where job_spec_hash = @hash",
            ("run_id", runB),
            ("hash", written.Value));

        var read = await world.ReadAsync(written.Value);

        read.IsSuccess.ShouldBeFalse();
        read.Error!.Code.ShouldBe(JobSpecRules.CorruptCode);
        read.Error.Status.ShouldBe(500);
    }

    [Fact]
    public async Task SameHashStoredForAnotherRun_WriteAnswersConflict_OneRow()
    {
        await using var world = await StartAsync();
        var runA = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var runB = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var spec = JobSpecSamples.Valid(runA, world.SuiteRevision, world.EnvironmentRevision);
        var written = await world.WriteAsync(runA, spec);
        written.IsSuccess.ShouldBeTrue(written.Error?.Message);
        await world.MutateOwnerAsync(
            "update public.job_spec set run_id = @run_id where job_spec_hash = @hash",
            ("run_id", runB),
            ("hash", written.Value));

        var conflict = await world.WriteAsync(runA, spec);

        conflict.IsSuccess.ShouldBeFalse();
        conflict.Error!.Code.ShouldBe(JobSpecRules.RunConflictCode);
        conflict.Error.Status.ShouldBe(409);
        (await world.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task PurgeArtifactMetadata_LeavesJobSpecUnchanged()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var written = await world.WriteAsync(runId, JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision));
        written.IsSuccess.ShouldBeTrue(written.Error?.Message);
        var id = await world.JobSpecIdAsync(written.Value);
        var before = await world.StoredSpecTextAsync(written.Value);
        var beforeCreated = await _fixture.ScalarAsync<string>(
            world.Database, $"select created_at::text from public.job_spec where id = '{id:D}'");

        var (removed, referenced) = await PurgeAsync(world);

        removed.ShouldBe(0);
        referenced.ShouldBe(0);
        (await _fixture.ScalarAsync<string>(
            world.Database, $"select spec::text from public.job_spec where id = '{id:D}'")).ShouldBe(before);
        (await _fixture.ScalarAsync<string>(
            world.Database, $"select created_at::text from public.job_spec where id = '{id:D}'")).ShouldBe(beforeCreated);
        (await world.ReadAsync(written.Value)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task WriteAndRead_LeaveNoDocumentValueInLogsTracesMetricsOrAudit()
    {
        const string Marker = "canary-7d3e";
        var logs = new CapturingLoggerProvider();
        using var telemetry = new TelemetryTexts();
        await using var world = await JobSpecTestWorld.StartAsync(
            _fixture,
            _hosts,
            services => services.AddLogging(builder => builder.AddProvider(logs).SetMinimumLevel(LogLevel.Trace)));
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var auditBefore = await _fixture.ScalarAsync<long>(
            world.Database, $"select count(*) from public.audit_log where org_id = '{world.Org:D}'");
        var spec = JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision) with
        {
            Repo = "https://github.com/" + Marker + "/checkout",
            Prepare = [new JobSpecStep<InstallDependenciesParams>("install_dependencies", new InstallDependenciesParams("workspace/" + Marker))],
            Execute = [new JobSpecStep<RunTestsParams>("run_tests", new RunTestsParams(["tests/" + Marker + "/login.spec.ts"]))],
            ArtifactPolicy = JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision).ArtifactPolicy with
            {
                AllowPaths = ["results/" + Marker],
            },
            SecretRefs = ["secret:API_TOKEN"],
        };

        var written = await world.WriteAsync(runId, spec);
        var read = await world.ReadAsync(written.Value);
        var refused = await world.WriteAsync(
            runId, spec with { Repo = "https://github.com/acme/" + JobSpecSamples.SecretValue });
        var refusedParams = await world.WriteAsync(
            runId,
            spec with
            {
                Execute = [new JobSpecStep<RunTestsParams>("run_tests", new RunTestsParams(["tests/@" + JobSpecSamples.SecretValue + ".ts"]))],
            });

        written.IsSuccess.ShouldBeTrue(written.Error?.Message);
        read.IsSuccess.ShouldBeTrue(read.Error?.Message);
        refused.IsSuccess.ShouldBeFalse();
        refusedParams.IsSuccess.ShouldBeFalse();
        var logTexts = logs.Entries.SelectMany(entry => entry.Texts).ToArray();
        logTexts.ShouldNotBeEmpty();
        var captured = logTexts.Concat(telemetry.Texts).ToArray();
        captured.ShouldNotContain(text => text.Contains(Marker, StringComparison.Ordinal));
        captured.ShouldNotContain(text => text.Contains(JobSpecSamples.SecretValue, StringComparison.Ordinal));
        captured.ShouldNotContain(text => text.Contains("secret:API_TOKEN", StringComparison.Ordinal));
        (await _fixture.ScalarAsync<long>(
            world.Database, $"select count(*) from public.audit_log where org_id = '{world.Org:D}'")).ShouldBe(auditBefore);
        TestContext.Current.SendDiagnosticMessage(
            $"job-spec log lines: {logTexts.Length}; telemetry texts: {telemetry.Texts.Length}");
    }

    private async Task<(int Removed, int Referenced)> PurgeAsync(JobSpecTestWorld world)
    {
        var token = TestContext.Current.CancellationToken;
        await using var connection = await _fixture.OpenSuperuserAsync(world.Database);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "set role evidgate_worker_sched; "
            + "select removed, referenced from evidgate.purge_artifact_metadata(@org, 90, now(), 10, false)";
        command.Parameters.AddWithValue("org", world.Org);
        await using var reader = await command.ExecuteReaderAsync(token);
        (await reader.ReadAsync(token)).ShouldBeTrue();
        return (reader.GetInt32(0), reader.GetInt32(1));
    }

    private sealed class TelemetryTexts : IDisposable
    {
        private readonly ConcurrentQueue<string> _texts = new();
        private readonly ActivityListener _activities;
        private readonly MeterListener _meters = new();

        internal TelemetryTexts()
        {
            _activities = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = Record,
            };
            ActivitySource.AddActivityListener(_activities);
            _meters.InstrumentPublished = (instrument, listener) => listener.EnableMeasurementEvents(instrument);
            _meters.SetMeasurementEventCallback<long>((instrument, _, tags, _) => Record(instrument.Name, tags));
            _meters.SetMeasurementEventCallback<int>((instrument, _, tags, _) => Record(instrument.Name, tags));
            _meters.SetMeasurementEventCallback<double>((instrument, _, tags, _) => Record(instrument.Name, tags));
            _meters.Start();
        }

        internal string[] Texts => [.. _texts];

        public void Dispose()
        {
            _meters.Dispose();
            _activities.Dispose();
        }

        private void Record(Activity activity)
        {
            _texts.Enqueue(activity.DisplayName);
            foreach (var tag in activity.TagObjects)
            {
                _texts.Enqueue($"{tag.Key}={tag.Value}");
            }

            foreach (var item in activity.Events)
            {
                _texts.Enqueue(item.Name);
                foreach (var tag in item.Tags)
                {
                    _texts.Enqueue($"{tag.Key}={tag.Value}");
                }
            }
        }

        private void Record(string name, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            foreach (var tag in tags)
            {
                _texts.Enqueue($"{name} {tag.Key}={tag.Value}");
            }
        }
    }
}
