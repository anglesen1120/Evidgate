using System.Security.Cryptography;
using System.Text;

namespace Isolation.Tests.RedTeam;

/// <summary>The three kinds of machine token.</summary>
public enum MachineKind
{
    /// <summary>A self-hosted agent's token.</summary>
    Agent,

    /// <summary>A platform worker's token.</summary>
    HostedWorker,

    /// <summary>The job token a claim hands a worker.</summary>
    HostedJob,
}

/// <summary>The ids one request names, so a probe can swap any of them for another org's or for nothing's.</summary>
/// <param name="Project">The project in the path.</param>
/// <param name="Run">The run.</param>
/// <param name="Job">The job.</param>
/// <param name="Lease">The job's lease.</param>
/// <param name="Artifact">The artifact.</param>
/// <param name="Script">The generated script.</param>
/// <param name="ExecutionKey">The planned execution.</param>
/// <param name="Shard">The producer slot's name, not an id: every run has a <c>shard-1</c>.</param>
/// <param name="ShardIndex">The slot's 1-based index.</param>
/// <param name="ManifestHash">The hash a finalize declares.</param>
internal sealed record MachineIds(
    Guid Project,
    Guid Run,
    Guid Job,
    Guid Lease,
    Guid Artifact,
    Guid Script,
    string ExecutionKey,
    string Shard,
    int ShardIndex,
    string ManifestHash)
{
    /// <summary>The ids of one seeded job.</summary>
    internal static MachineIds Of(MachineJob job) => new(
        job.ProjectId, job.RunId, job.JobId, job.LeaseId, job.ArtifactId, job.ScriptId,
        job.ExecutionKey, job.ShardId, job.ShardIndex, job.ManifestHash);

    /// <summary>These ids with every one of <paramref name="fields"/> taken from <paramref name="other"/>.</summary>
    internal MachineIds With(MachineIds other, IEnumerable<IdField> fields) => fields.Aggregate(this, (ids, field) => field switch
    {
        IdField.Project => ids with { Project = other.Project },
        IdField.Run => ids with { Run = other.Run },
        IdField.Job => ids with { Job = other.Job },
        IdField.Lease => ids with { Lease = other.Lease },
        IdField.Artifact => ids with { Artifact = other.Artifact },
        IdField.Script => ids with { Script = other.Script },
        _ => throw new ArgumentOutOfRangeException(nameof(fields), field, "no such id"),
    });

    /// <summary>Ids that name nothing anywhere.</summary>
    internal static MachineIds Nonexistent(MachineIds shape) => shape with
    {
        Project = Guid.CreateVersion7(),
        Run = Guid.CreateVersion7(),
        Job = Guid.CreateVersion7(),
        Lease = Guid.CreateVersion7(),
        Artifact = Guid.CreateVersion7(),
        Script = Guid.CreateVersion7(),
        ExecutionKey = Convert.ToHexStringLower(SHA256.HashData(Guid.NewGuid().ToByteArray())),
    };

    /// <summary>Every guid, for the leak check: an answer may repeat what the caller sent.</summary>
    internal Guid[] Guids => [Project, Run, Job, Lease, Artifact, Script];
}

/// <summary>An id a request names.</summary>
internal enum IdField
{
    Project,
    Run,
    Job,
    Lease,
    Artifact,
    Script,
}

/// <summary>One machine route, and the ids that decide whose row it reaches.</summary>
internal sealed record MachineRoute(string Name, IReadOnlyList<MachineKind> Kinds, IReadOnlyList<IdField> Ids);

/// <summary>The closed table of routes a machine token may call, and the request each takes.</summary>
internal static class MachineRoutes
{
    internal const string AgentClaim = "POST /v1/agents/jobs/claim";
    internal const string WorkerClaim = "POST /v1/hosted-workers/jobs/claim";
    internal const string Heartbeat = "POST /v1/jobs/{j}/heartbeat";
    internal const string Events = "POST /v1/runs/{r}/events";
    internal const string Finalize = "POST /v1/runs/{r}/finalize";
    internal const string UploadUrl = "POST /v1/artifacts/upload-url";
    internal const string Complete = "POST /v1/artifacts/{a:guid}/complete";
    internal const string Revision = "GET /v1/projects/{p}/generated-scripts/{s}/revision";

    private static readonly MachineKind[] Holders = [MachineKind.Agent, MachineKind.HostedJob];

    /// <summary>Every route that is open to some machine token. A route the host serves that is not here fails.</summary>
    internal static readonly IReadOnlyList<MachineRoute> All =
    [
        new(AgentClaim, [MachineKind.Agent], []),
        new(WorkerClaim, [MachineKind.HostedWorker], []),
        new(Heartbeat, Holders, [IdField.Job, IdField.Lease]),
        new(Events, Holders, [IdField.Run, IdField.Job]),
        new(Finalize, Holders, [IdField.Run]),
        new(UploadUrl, Holders, [IdField.Run]),
        new(Complete, Holders, [IdField.Artifact]),
        new(Revision, [MachineKind.HostedJob], [IdField.Project, IdField.Script]),
    ];

    /// <summary>The bytes of an upload: a zip signature, which is what the trace kind accepts.</summary>
    internal static byte[] TraceBytes()
    {
        var body = new byte[1024];
        "PK\u0003\u0004"u8.CopyTo(body);
        body.AsSpan(4).Fill((byte)'A');
        return body;
    }

    /// <summary>The upload-url body for one file of <paramref name="ids"/>' execution.</summary>
    internal static object UploadBody(MachineIds ids)
    {
        var bytes = TraceBytes();
        return new
        {
            run_id = ids.Run,
            producer_id = ids.Shard,
            execution_key = ids.ExecutionKey,
            attempt_no = 1,
            kind = "trace",
            media_type = "application/zip",
            bytes = bytes.LongLength,
            sha256 = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes)),
        };
    }

    /// <summary>The request of <paramref name="route"/> that names <paramref name="ids"/>.</summary>
    internal static HttpRequestMessage Request(string route, MachineIds ids)
    {
        var parts = route.Split(' ', 2);
        var path = parts[1]
            .Replace("{p}", ids.Project.ToString("D"), StringComparison.Ordinal)
            .Replace("{r}", ids.Run.ToString("D"), StringComparison.Ordinal)
            .Replace("{j}", ids.Job.ToString("D"), StringComparison.Ordinal)
            .Replace("{s}", ids.Script.ToString("D"), StringComparison.Ordinal)
            .Replace("{a:guid}", ids.Artifact.ToString("D"), StringComparison.Ordinal);
        var request = new HttpRequestMessage(new HttpMethod(parts[0]), path);
        if (request.Method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        }

        if (Body(route, ids) is { } body)
        {
            request.Content = new StringContent(
                System.Text.Json.JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }

        return request;
    }

    private static object? Body(string route, MachineIds ids) => route switch
    {
        Heartbeat => new { lease_id = ids.Lease, epoch = 1 },
        UploadUrl => UploadBody(ids),
        Finalize => new
        {
            producer_id = ids.Shard,
            shard = ids.ShardIndex,
            last_sequence = 1,
            count = 1,
            manifest_hash = ids.ManifestHash,
        },
        Events => new
        {
            schema_version = 1,
            events = new[]
            {
                new
                {
                    schema_version = 1,
                    event_id = Guid.CreateVersion7(),
                    producer_id = ids.Shard,
                    sequence = 1,
                    job_id = ids.Job,
                    epoch = 1,
                    execution_key = ids.ExecutionKey,
                    attempt_no = 1,
                    type = "test.finished",
                    occurred_at = "2026-09-26T10:15:30Z",
                    artifact_ids = Array.Empty<Guid>(),
                    ext = new { schema = "playwright/1" },
                    status = "passed",
                },
            },
        },
        _ => null,
    };
}
