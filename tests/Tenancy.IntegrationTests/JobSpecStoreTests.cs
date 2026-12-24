using System.Text;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The immutable job document through the real host and a real PostgreSQL: the writer's canonical hash, the
/// one-row-per-content store, the stored document the reader verifies, and the statement budgets.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class JobSpecStoreTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    private readonly TenancyHostPool _hosts = hosts;

    private Task<JobSpecTestWorld> StartAsync() => JobSpecTestWorld.StartAsync(_fixture, _hosts);

    [Fact]
    public async Task SameDocumentTwice_ReturnsSameHash_AndStoresOneRow()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var spec = JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision);

        var first = await world.WriteAsync(runId, spec);
        var second = await world.WriteAsync(runId, spec);

        first.IsSuccess.ShouldBeTrue(first.Error?.Message);
        second.IsSuccess.ShouldBeTrue(second.Error?.Message);
        second.Value.ShouldBe(first.Value);
        (await world.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task StoredDocument_RecanonicalisesToTheSameHash_AndReadsBack()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var spec = JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision);
        var written = await world.WriteAsync(runId, spec);
        written.IsSuccess.ShouldBeTrue(written.Error?.Message);

        // jsonb reorders members and prints spacing; canonicalising the stored text must still match the key.
        var storedText = await world.StoredSpecTextAsync(written.Value);
        JobSpecCodec.Hash(JobSpecCodec.Canonicalize(storedText)).ShouldBe(written.Value);

        var read = await world.ReadAsync(written.Value);
        read.IsSuccess.ShouldBeTrue(read.Error?.Message);
        read.Value.JobSpecHash.ShouldBe(written.Value);
        read.Value.RunId.ShouldBe(runId);
        read.Value.Spec.QueueTimeoutS.ShouldBe(spec.QueueTimeoutS);
        read.Value.Spec.Execute[0].Params.Selectors.ShouldBe(spec.Execute[0].Params.Selectors);
        JobSpecCodec.Hash(JobSpecCodec.Canonicalize(read.Value.Spec)).ShouldBe(written.Value);
        Encoding.UTF8.GetString(JobSpecCodec.Canonicalize(read.Value.Spec))
            .ShouldBe(Encoding.UTF8.GetString(JobSpecCodec.Canonicalize(spec)));
    }

    [Fact]
    public async Task ParallelWriters_SecondWaitsOnFirstsUncommittedInsert_OneRowSameHash()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var spec = JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision);
        var token = TestContext.Current.CancellationToken;
        using var firstWritten = new SemaphoreSlim(0, 1);
        using var releaseFirst = new SemaphoreSlim(0, 1);
        Task<string> first;
        Task<string> second;

        // Each racing writer runs in its own async flow: a Task.Run without flow suppression would inherit the
        // caller's execution context and the factory would refuse a second scope in it.
        using (ExecutionContext.SuppressFlow())
        {
            first = Task.Run(() => WriteInOwnScopeAsync(world, runId, spec, async () =>
            {
                firstWritten.Release();
                await releaseFirst.WaitAsync(token).ConfigureAwait(false);
            }, token));
            second = Task.Run(async () =>
            {
                await firstWritten.WaitAsync(token).ConfigureAwait(false);
                return await WriteInOwnScopeAsync(world, runId, spec, beforeCommit: null, token).ConfigureAwait(false);
            });
        }

        // The database itself says the second insert is waiting on the first writer's uncommitted row.
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (await _fixture.ScalarAsync<long>(
            world.Database,
            "select count(*) from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock' "
                + "and query like 'insert into public.job_spec%'") == 0)
        {
            second.IsCompleted.ShouldBeFalse("the second writer finished without waiting on the first");
            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline);
            await Task.Delay(25, token);
        }

        releaseFirst.Release();

        var hashes = await Task.WhenAll(first, second);
        hashes[0].ShouldBe(hashes[1]);
        (await world.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task ChangedMutableFields_EachProduceDistinctHashAndRow()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var spec = JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision);
        var variants = new (string Name, JobSpec Spec)[]
        {
            ("base", spec),
            ("repo", spec with { Repo = JobSpecSamples.OtherRepo }),
            ("commit", spec with { Commit = JobSpecSamples.OtherCommit }),
            ("app_digest", spec with { AppDigest = JobSpecSamples.SecondaryDigest }),
            ("engine_version", spec with { Engine = spec.Engine with { Version = "1.51.0" } }),
            ("engine_image", spec with { Engine = spec.Engine with { ImageDigest = JobSpecSamples.OtherDigest } }),
            ("queue_timeout", spec with { QueueTimeoutS = spec.QueueTimeoutS + 1 }),
            ("execution_timeout", spec with { ExecutionTimeoutS = spec.ExecutionTimeoutS + 1 }),
            ("memory_mb", spec with { Limits = spec.Limits with { MemoryMb = spec.Limits.MemoryMb + 1 } }),
            ("wall_clock_s", spec with { Limits = spec.Limits with { WallClockS = spec.Limits.WallClockS + 1 } }),
            ("cpu_ms", spec with { Limits = spec.Limits with { CpuMs = 1000 } }),
            ("secret_ref", spec with { SecretRefs = ["secret:API_TOKEN"] }),
            ("side_effecting", spec with { SideEffecting = true }),
        };

        await AssertDistinctHashesAsync(world, runId, variants);
    }

    [Fact]
    public async Task ChangedArtifactPolicyFields_EachProduceDistinctHashAndRow()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var spec = JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision);
        var variants = new (string Name, JobSpec Spec)[]
        {
            ("base", spec),
            ("allow_paths", spec with { ArtifactPolicy = spec.ArtifactPolicy with { AllowPaths = ["test-results"] } }),
            ("max_bytes", spec with { ArtifactPolicy = spec.ArtifactPolicy with { MaxBytes = spec.ArtifactPolicy.MaxBytes + 1 } }),
            ("kinds", spec with { ArtifactPolicy = spec.ArtifactPolicy with { Kinds = ["trace"] } }),
            ("sensitivity", spec with { ArtifactPolicy = spec.ArtifactPolicy with { DefaultSensitivity = "sensitive" } }),
        };

        await AssertDistinctHashesAsync(world, runId, variants);
    }

    [Fact]
    public async Task AnotherSuiteOrEnvironmentRevisionRun_StoresItsOwnDocument()
    {
        await using var world = await StartAsync();
        var runA = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var runB = await world.SeedRunAsync(world.OtherSuiteRevision, world.EnvironmentRevision);
        var runC = await world.SeedRunAsync(world.SuiteRevision, world.NextEnvironmentRevision);

        var first = await world.WriteAsync(runA, JobSpecSamples.Valid(runA, world.SuiteRevision, world.EnvironmentRevision));
        var second = await world.WriteAsync(runB, JobSpecSamples.Valid(runB, world.OtherSuiteRevision, world.EnvironmentRevision));
        var third = await world.WriteAsync(runC, JobSpecSamples.Valid(runC, world.SuiteRevision, world.NextEnvironmentRevision));

        first.IsSuccess.ShouldBeTrue(first.Error?.Message);
        second.IsSuccess.ShouldBeTrue(second.Error?.Message);
        third.IsSuccess.ShouldBeTrue(third.Error?.Message);
        new[] { first.Value, second.Value, third.Value }.Distinct(StringComparer.Ordinal).Count().ShouldBe(3);
        (await world.CountAsync()).ShouldBe(3);
    }

    [Fact]
    public async Task EmptySecretRefs_IsAccepted_ThoughTheEnvironmentDeclaresRefs()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var spec = JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision) with { SecretRefs = [] };

        var written = await world.WriteAsync(runId, spec);

        written.IsSuccess.ShouldBeTrue(written.Error?.Message);
        (await world.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task LargeIntegersAndVietnameseUnicode_RoundTripToTheWrittenHash()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var baseSpec = JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision);
        const string Nfc = "người_dùng/đăng_nhập.spec.ts";
        var nfd = Nfc.Normalize(NormalizationForm.FormD);
        nfd.ShouldNotBe(Nfc, "the decomposed form is a different byte sequence");
        var maxed = baseSpec with
        {
            QueueTimeoutS = 604800,
            ExecutionTimeoutS = 86400,
            Limits = new JobSpecLimits(1_048_576, 86400, 604_800_000),
            ArtifactPolicy = baseSpec.ArtifactPolicy with { MaxBytes = 1_099_511_627_776 },
            Execute = [new JobSpecStep<RunTestsParams>("run_tests", new RunTestsParams([Nfc]))],
        };

        var written = await world.WriteAsync(runId, maxed);
        written.IsSuccess.ShouldBeTrue(written.Error?.Message);
        var read = await world.ReadAsync(written.Value);
        read.IsSuccess.ShouldBeTrue(read.Error?.Message);
        read.Value.Spec.QueueTimeoutS.ShouldBe(604800);
        read.Value.Spec.ExecutionTimeoutS.ShouldBe(86400);
        read.Value.Spec.Limits.CpuMs.ShouldBe(604_800_000);
        read.Value.Spec.ArtifactPolicy.MaxBytes.ShouldBe(1_099_511_627_776);
        read.Value.Spec.Execute[0].Params.Selectors[0].ShouldBe(Nfc);

        // Canonicalisation does not normalise Unicode: the decomposed text is its own document with its own hash.
        var decomposed = maxed with
        {
            Execute = [new JobSpecStep<RunTestsParams>("run_tests", new RunTestsParams([nfd]))],
        };
        var nfdWritten = await world.WriteAsync(runId, decomposed);
        nfdWritten.IsSuccess.ShouldBeTrue(nfdWritten.Error?.Message);
        nfdWritten.Value.ShouldNotBe(written.Value);
        var nfdRead = await world.ReadAsync(nfdWritten.Value);
        nfdRead.IsSuccess.ShouldBeTrue(nfdRead.Error?.Message);
        nfdRead.Value.Spec.Execute[0].Params.Selectors[0].ShouldBe(nfd);
        JobSpecCodec.Hash(JobSpecCodec.Canonicalize(await world.StoredSpecTextAsync(written.Value))).ShouldBe(written.Value);
        JobSpecCodec.Hash(JobSpecCodec.Canonicalize(await world.StoredSpecTextAsync(nfdWritten.Value))).ShouldBe(nfdWritten.Value);
        (await world.CountAsync()).ShouldBe(2);
    }

    [Fact]
    public async Task WriteIsThreeStatements_ReadIsOne()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var spec = JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision);
        await using var scope = await ContractScope.BeginAsync(world.Api, world.Org);
        var writer = scope.Resolve<IJobSpecWriter>();
        var reader = scope.Resolve<IJobSpecReader>();
        var token = TestContext.Current.CancellationToken;

        world.Api.Statements.Clear();
        var written = await writer.WriteAsync(runId, spec, token);
        written.IsSuccess.ShouldBeTrue(written.Error?.Message);
        world.Api.Statements.Snapshot().Count.ShouldBe(3);

        world.Api.Statements.Clear();
        var repeated = await writer.WriteAsync(runId, spec, token);
        repeated.IsSuccess.ShouldBeTrue(repeated.Error?.Message);
        world.Api.Statements.Snapshot().Count.ShouldBe(3);

        world.Api.Statements.Clear();
        var read = await reader.ReadAsync(written.Value, token);
        read.IsSuccess.ShouldBeTrue(read.Error?.Message);
        world.Api.Statements.Snapshot().Count.ShouldBe(1);

        await scope.CommitAsync();
    }

    [Fact]
    public async Task Read_UnknownMalformedAndAnotherTenant_AllAnswerTheSameNotFound()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var written = await world.WriteAsync(runId, JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision));
        written.IsSuccess.ShouldBeTrue(written.Error?.Message);

        var foreign = await world.ReadAsync(written.Value, world.ForeignOrg);
        var malformed = await world.ReadAsync("sha256:not-hex");
        var unknown = await world.ReadAsync("sha256:" + new string('0', 64));

        foreach (var result in new[] { foreign, malformed, unknown })
        {
            result.IsSuccess.ShouldBeFalse();
            result.Error!.Code.ShouldBe("not_found");
            result.Error.Status.ShouldBe(404);
            result.Error.Message.ShouldBe(foreign.Error!.Message);
        }
    }

    private static async Task AssertDistinctHashesAsync(
        JobSpecTestWorld world,
        Guid runId,
        (string Name, JobSpec Spec)[] variants)
    {
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, spec) in variants)
        {
            var written = await world.WriteAsync(runId, spec);
            written.IsSuccess.ShouldBeTrue($"{name}: {written.Error?.Message}");
            hashes.Add(written.Value).ShouldBeTrue($"{name} reused an earlier hash");
        }

        (await world.CountAsync()).ShouldBe(variants.Length);
    }

    /// <summary>One writer transaction on its own async flow and connection; optionally pauses before committing.</summary>
    private static async Task<string> WriteInOwnScopeAsync(
        JobSpecTestWorld world,
        Guid runId,
        JobSpec spec,
        Func<Task>? beforeCommit,
        CancellationToken token)
    {
        await using var services = world.Api.Services.CreateAsyncScope();
        var provider = services.ServiceProvider;
        var scopes = provider.GetRequiredService<ITenantScopeFactory>();
        await using var scope = await scopes.BeginAsync(world.Org, null, false, token);
        var result = await provider.GetRequiredService<IJobSpecWriter>().WriteAsync(runId, spec, token);
        result.IsSuccess.ShouldBeTrue(result.Error?.Message);
        if (beforeCommit is not null)
        {
            await beforeCommit().ConfigureAwait(false);
        }

        await scope.CommitAsync(token);
        return result.Value;
    }
}
