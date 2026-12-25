using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using Evidgate.BuildingBlocks.ObjectStorage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;

namespace Tenancy.IntegrationTests;

/// <summary>The job and its shard, as the agent-write suites seed and assert them.</summary>
internal sealed record AgentJobSeed(Guid JobId, string ProducerId, int ShardIndex);

/// <summary>
/// A deterministic, thread-safe object store for the agent-write suites: it keeps every object the routes read
/// or copy and counts the presigns, copies and deletes so a refusal can prove it reached no storage call.
/// </summary>
internal sealed class RecordingObjectStorage : IObjectStorage
{
    private readonly object _gate = new();
    private readonly Dictionary<string, byte[]> _objects = new(StringComparer.Ordinal);
    private int _copies;
    private int _deletes;
    private int _presigns;

    internal int Copies => Volatile.Read(ref _copies);

    internal int Deletes => Volatile.Read(ref _deletes);

    internal int Presigns => Volatile.Read(ref _presigns);

    /// <summary>What every read throws, as an unreachable store would; null reads normally.</summary>
    internal Exception? GetFailure { get; set; }

    /// <summary>Stores the bytes under <paramref name="key"/> as the client's PUT would have.</summary>
    internal void Put(string key, byte[] bytes)
    {
        lock (_gate)
        {
            _objects[key] = bytes.ToArray();
        }
    }

    internal bool Contains(string key)
    {
        lock (_gate)
        {
            return _objects.ContainsKey(key);
        }
    }

    public PresignedPut PresignPut(PresignPutRequest request)
    {
        Interlocked.Increment(ref _presigns);
        return new PresignedPut(
            new Uri("https://store.test/put"),
            new Dictionary<string, string>(StringComparer.Ordinal),
            DateTimeOffset.UtcNow.AddMinutes(10));
    }

    public PresignedGet PresignGet(string objectKey) =>
        new(new Uri("https://store.test/get"), DateTimeOffset.UtcNow.AddMinutes(10));

    public Task<ObjectHead?> HeadAsync(string objectKey, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_objects.TryGetValue(objectKey, out var bytes)
                ? new ObjectHead(bytes.LongLength, Sha(bytes), "\"" + Sha(bytes) + "\"")
                : null);
        }
    }

    public Task<byte[]?> ReadPrefixAsync(
        string objectKey, int maxBytes, CancellationToken cancellationToken, string? ifMatch = null)
    {
        lock (_gate)
        {
            if (!_objects.TryGetValue(objectKey, out var bytes))
            {
                return Task.FromResult<byte[]?>(null);
            }

            var etag = "\"" + Sha(bytes) + "\"";
            if (ifMatch is not null && !string.Equals(ifMatch, etag, StringComparison.Ordinal))
            {
                throw new ObjectStorageException("read", "PreconditionFailed", HttpStatusCode.PreconditionFailed);
            }

            return Task.FromResult<byte[]?>(bytes[..Math.Min(bytes.Length, maxBytes)]);
        }
    }

    public Task<byte[]?> GetAsync(string objectKey, long maxBytes, CancellationToken cancellationToken)
    {
        if (GetFailure is { } failure)
        {
            return Task.FromException<byte[]?>(failure);
        }

        lock (_gate)
        {
            return Task.FromResult(_objects.TryGetValue(objectKey, out var bytes) ? bytes.ToArray() : null);
        }
    }

    public Task CopyAsync(string sourceKey, string destinationKey, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_objects.TryGetValue(sourceKey, out var bytes))
            {
                throw new ObjectStorageException("copy", "NoSuchKey", HttpStatusCode.NotFound);
            }

            _objects[destinationKey] = bytes.ToArray();
        }

        Interlocked.Increment(ref _copies);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string objectKey, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _objects.Remove(objectKey);
        }

        Interlocked.Increment(ref _deletes);
        return Task.CompletedTask;
    }

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}

/// <summary>The agent-write suites' arrange and observe helpers beside the lease suites' own.</summary>
internal sealed partial class JobLeaseWorld
{
    /// <summary>One world whose API host writes to <paramref name="storage"/> instead of the external store.</summary>
    internal static async Task<JobLeaseWorld> StartWithStorageAsync(
        PostgresTenancyFixture fixture, TenancyHostPool hosts, IObjectStorage storage)
    {
        var specs = await JobSpecTestWorld.StartAsync(fixture, hosts);
        var admin = await SeedMemberAsync(fixture, specs.Database, specs.Org);
        var host = TenancyApiFactory.Ci(
            fixture.AppConnectionString(specs.Database),
            services: services =>
            {
                services.RemoveAll<IObjectStorage>();
                services.AddSingleton(storage);
            });

        return new JobLeaseWorld(fixture, specs, host, admin.User);
    }

    /// <summary>One queued job of <paramref name="pool"/> on the already-seeded run, with its own shard.</summary>
    internal async Task<AgentJobSeed> SeedAgentJobAsync(Guid pool, Guid runId)
    {
        var jobId = await SeedJobAsync(pool, runId: runId);
        var producerId = await _fixture.ScalarAsync<string>(
            Database, $"select shard_id from public.job where id = '{jobId:D}'");
        var shardIndex = int.Parse(producerId["shard-".Length..], CultureInfo.InvariantCulture);

        return new AgentJobSeed(jobId, producerId, shardIndex);
    }

    /// <summary>One planned execution key of <paramref name="runId"/> in <paramref name="shardId"/>.</summary>
    internal async Task PlanKeyAsync(Guid runId, string executionKey, string shardId)
    {
        var caseId = Guid.CreateVersion7();
        var revisionId = Guid.CreateVersion7();
        var hash = "sha256:" + new string('a', 64);
        await _fixture.ExecuteAsync(
            Database,
            $"""
             insert into public.test_case (id, org_id, project_id, annotation_id, name, framework, first_seen_commit)
             values ('{caseId}', '{Org}', '{Project}', '{Guid.CreateVersion7()}', 'probe', 'playwright', 'abcdef0');
             insert into public.test_revision
                 (id, org_id, case_id, revision_hash, commit_sha, file_path, framework, content_sha256, assertion_hash)
             values ('{revisionId}', '{Org}', '{caseId}', '{hash}', 'abcdef0', 'a', 'playwright', '{hash}', '{hash}');
             insert into public.planned_execution
                 (id, org_id, run_id, execution_key, case_revision_id, variant_hash, target_env, shard_id, required)
             values ('{Guid.CreateVersion7()}', '{Org}', '{runId:D}', '{executionKey}', '{revisionId}', '{hash}',
                     'staging', '{shardId}', true);
             """);
    }

    /// <summary>One unbound producer slot of <paramref name="runId"/> and its 1-based shard index.</summary>
    internal Task SeedSlotAsync(Guid runId, string producerId, int shardIndex) =>
        _fixture.ExecuteAsync(
            Database,
            $"""
             insert into public.producer_slot (id, org_id, run_id, shard_index, producer_id, bound_token_jti)
             values ('{Guid.CreateVersion7()}', '{Org}', '{runId:D}', {shardIndex}, '{producerId}', null)
             on conflict do nothing
             """);

    /// <summary>Claims as <paramref name="agent"/> and expects the job handed out to be <paramref name="jobId"/>.</summary>
    internal async Task<HeldJob> ClaimHeldAsync(LeaseAgent agent, Guid runId, Guid jobId)
    {
        var claimed = await ClaimAsync(agent);
        claimed.Status.ShouldBe(HttpStatusCode.OK, claimed.ErrorMessage);
        var job = HeartbeatSteps.ClaimedJob(claimed).ShouldNotBeNull("the pool's queued job is handed out");
        job.GetProperty("job_id").GetGuid().ShouldBe(jobId);

        return new HeldJob(
            agent,
            runId,
            jobId,
            job.GetProperty("lease_id").GetGuid(),
            job.GetProperty("epoch").GetInt32(),
            job.GetProperty("expires_at").GetDateTimeOffset());
    }

    /// <summary>The run's committed manifest hash, as a finalize body must declare it.</summary>
    internal Task<string> ManifestHashAsync(Guid runId) =>
        _fixture.ScalarAsync<string>(
            Database,
            $"""
             select m.manifest_hash from public.manifest m
               join public.run r on r.org_id = m.org_id and r.manifest_id = m.id
              where r.id = '{runId:D}'
             """);

    /// <summary>One artifact's committed state.</summary>
    internal Task<string> ArtifactStateAsync(Guid artifactId) =>
        _fixture.ScalarAsync<string>(Database, $"select state from public.artifact where id = '{artifactId:D}'");

    /// <summary>The artifacts minted under one run.</summary>
    internal Task<long> ArtifactCountAsync(Guid runId) =>
        _fixture.ScalarAsync<long>(Database, $"select count(*) from public.artifact where run_id = '{runId:D}'");

    /// <summary>Whether the producer slot of <paramref name="producerId"/> has been closed.</summary>
    internal Task<bool> SlotClosedAsync(Guid runId, string producerId) =>
        _fixture.ScalarAsync<bool>(
            Database,
            $"""
             select closed_at is not null from public.producer_slot
              where org_id = '{Org}' and run_id = '{runId:D}' and producer_id = '{producerId}'
             """);

    /// <summary>The organization's outbox rows by task type; the database is shared with other worlds.</summary>
    internal Task<string> OutboxTasksAsync() => _fixture.ScalarAsync<string>(
        Database,
        $"select coalesce(string_agg(task_type, ',' order by task_type), '') from public.outbox where org_id = '{Org}'");
}
