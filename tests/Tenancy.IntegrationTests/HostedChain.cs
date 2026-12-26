using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Shouldly;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>One queued hosted run: what a test names it by.</summary>
internal sealed record QueuedHostedRun(Guid RunId, Guid JobId, string ExecutionKey);

/// <summary>A platform worker with the worker token it got for its signed assertion.</summary>
internal sealed record HostedWorkerCredential(Guid Id, string Token);

/// <summary>A claimed job as the worker knows it from the claim answer, the job token included.</summary>
internal sealed record HeldHostedJob(
    Guid RunId,
    Guid JobId,
    Guid LeaseId,
    int Epoch,
    string ProducerId,
    int Shard,
    string ManifestHash,
    Guid ProjectId,
    Guid ScriptId,
    string Token,
    DateTimeOffset TokenExpiresAt);

/// <summary>The hosted worker's side of the real HTTP routes: token exchange, claim and the job token's calls.</summary>
internal static class HostedChain
{
    private const string Audience = "urn:evidgate:hosted-workers:token";

    /// <summary>Admission on, and the signing keys the worker and job tokens need.</summary>
    internal static Dictionary<string, string?> Configuration()
    {
        var configuration = HostedRunWorld.Admitted();
        foreach (var (key, value) in TenancyApiFactory.Keys.Configuration)
        {
            configuration[key] = value;
        }

        return configuration;
    }

    internal static async Task<QueuedHostedRun> QueueAsync(HostedRunWorld hosted)
    {
        var created = await hosted.CreateAsync();
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Id("run_id");
        var jobId = await hosted.Fixture.ScalarAsync<Guid>(
            hosted.Database, $"select id from public.job where run_id = '{runId:D}'");
        var executionKey = await hosted.Fixture.ScalarAsync<string>(
            hosted.Database, $"select execution_key from public.planned_execution where run_id = '{runId:D}'");
        return new QueuedHostedRun(runId, jobId, executionKey);
    }

    /// <summary>A worker row with a real key, then the token exchange over HTTP.</summary>
    internal static async Task<HostedWorkerCredential> AddWorkerAsync(HostedRunWorld hosted)
    {
        var worker = Guid.CreateVersion7();
        var operatorId = Guid.CreateVersion7();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await hosted.Fixture.ExecuteAsync(
            hosted.Database,
            $"""
             insert into public.platform_operator (id, issuer, subject)
             values ('{operatorId:D}', 'https://idp.example.test', '{operatorId:D}');
             insert into public.hosted_worker (id, name, public_key, expires_at, created_by)
             values ('{worker:D}', 'chain-test', decode('{Convert.ToHexString(key.ExportSubjectPublicKeyInfo())}', 'hex'),
                     now() + interval '1 day', '{operatorId:D}')
             """);
        var answer = await hosted.Client.SendAsync(
            HttpMethod.Post,
            "/v1/hosted-workers/token",
            _ => { },
            new { assertion = JobLeaseWorld.SignAssertion(key, worker, Audience) });
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body.GetRawText());
        return new HostedWorkerCredential(worker, answer.Text("token")!);
    }

    internal static Task<ApiAnswer> ClaimAsync(HttpClient client, HostedWorkerCredential worker, string? key = null) =>
        client.SendAsync(
            HttpMethod.Post,
            "/v1/hosted-workers/jobs/claim",
            Bearer(worker.Token),
            body: null,
            idempotencyKey: key ?? NewKey());

    internal static async Task<HeldHostedJob> ClaimJobAsync(
        HttpClient client, HostedWorkerCredential worker, string? key = null) =>
        HeldOf(await ClaimAsync(client, worker, key)).ShouldNotBeNull("the claim answered no job");

    /// <summary>The job of a 200 claim answer, or null when it handed out nothing.</summary>
    internal static HeldHostedJob? HeldOf(ApiAnswer answer)
    {
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body.GetRawText());
        var job = answer.Body.GetProperty("job");
        if (job.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        // The answer names no run: the worker reads it from the job document's run namespace, as an agent does.
        var runNamespace = job.GetProperty("job_spec").GetProperty("run_namespace").GetString()!;
        return new HeldHostedJob(
            Guid.ParseExact(runNamespace["run-".Length..], "N"),
            job.GetProperty("job_id").GetGuid(),
            job.GetProperty("lease_id").GetGuid(),
            job.GetProperty("epoch").GetInt32(),
            job.GetProperty("producer_id").GetString()!,
            job.GetProperty("shard").GetInt32(),
            job.GetProperty("manifest_hash").GetString()!,
            job.GetProperty("project_id").GetGuid(),
            job.GetProperty("script_id").GetGuid(),
            job.GetProperty("job_token").GetString()!,
            job.GetProperty("job_token_expires_at").GetDateTimeOffset());
    }

    internal static Action<HttpRequestHeaders> Bearer(string token) =>
        headers => headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

    internal static Task<ApiAnswer> HeartbeatAsync(HttpClient client, HeldHostedJob held, string? status = null) =>
        client.SendAsync(
            HttpMethod.Post,
            $"/v1/jobs/{held.JobId:D}/heartbeat",
            Bearer(held.Token),
            status is null
                ? new { lease_id = held.LeaseId, epoch = held.Epoch }
                : (object)new { lease_id = held.LeaseId, epoch = held.Epoch, status });

    internal static Dictionary<string, object?> Event(
        HeldHostedJob held, string executionKey, long sequence = 1, string status = "passed") =>
        JobLeaseWorld.AgentEvent(
            Guid.CreateVersion7(), executionKey, sequence, held.JobId, held.Epoch, held.ProducerId, status: status);

    internal static Task<ApiAnswer> EventsAsync(
        HttpClient client, HeldHostedJob held, params Dictionary<string, object?>[] events) =>
        client.SendAsync(
            HttpMethod.Post,
            $"/v1/runs/{held.RunId:D}/events",
            Bearer(held.Token),
            IngestEventBatchTests.Batch([.. events]));

    internal static Task<ApiAnswer> UploadUrlAsync(HttpClient client, HeldHostedJob held, string executionKey) =>
        client.SendAsync(
            HttpMethod.Post,
            "/v1/artifacts/upload-url",
            Bearer(held.Token),
            AgentWriteTests.UploadBody(held.RunId, held.ProducerId, executionKey, 1, AgentWriteTests.TraceBody()),
            NewKey());

    /// <summary>Upload URL, the worker's PUT into <paramref name="storage"/>, and the answer's artifact id.</summary>
    internal static async Task<Guid> UploadAsync(
        HttpClient client, RecordingObjectStorage storage, HeldHostedJob held, string executionKey)
    {
        var answer = await UploadUrlAsync(client, held, executionKey);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body.GetRawText());
        storage.Put(answer.Text("object_key")!, AgentWriteTests.TraceBody());
        return answer.Id("artifact_id");
    }

    internal static Task<ApiAnswer> CompleteAsync(HttpClient client, HeldHostedJob held, Guid artifactId) =>
        client.SendAsync(
            HttpMethod.Post,
            $"/v1/artifacts/{artifactId:D}/complete",
            Bearer(held.Token),
            body: null,
            idempotencyKey: NewKey());

    internal static Task<ApiAnswer> FinalizeAsync(
        HttpClient client, HeldHostedJob held, long lastSequence = 1, string? key = null) =>
        client.SendAsync(
            HttpMethod.Post,
            $"/v1/runs/{held.RunId:D}/finalize",
            Bearer(held.Token),
            new
            {
                producer_id = held.ProducerId,
                shard = held.Shard,
                last_sequence = lastSequence,
                count = lastSequence,
                manifest_hash = held.ManifestHash,
            },
            key ?? NewKey());

    internal static Task<ApiAnswer> RevisionAsync(HttpClient client, string token, Guid project, Guid script) =>
        client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{project:D}/generated-scripts/{script:D}/revision", Bearer(token));

    internal static Task ExpireLeaseAsync(HostedRunWorld hosted, Guid leaseId) =>
        hosted.Fixture.ExecuteAsync(
            hosted.Database,
            $"update public.job_lease set expires_at = now() - interval '1 second' where id = '{leaseId:D}'");

    /// <summary>Everything a job token could leave behind on a run, as one comparable line.</summary>
    internal static Task<string> RunRowsAsync(HostedRunWorld hosted, Guid runId) =>
        hosted.Fixture.ScalarAsync<string>(
            hosted.Database,
            $"""
             select concat_ws(' ',
               'events=' || (select count(*) from public.event where run_id = r.id),
               'attempts=' || (select count(*) from public.case_attempt where run_id = r.id),
               'artifacts=' || coalesce((select string_agg(state, ',' order by id) from public.artifact where run_id = r.id), ''),
               'slot=' || (select string_agg(last_sequence || '/' || (closed_at is not null), ',')
                             from public.producer_slot where run_id = r.id),
               'jobs=' || (select string_agg(state || '/' || epoch, ',') from public.job where run_id = r.id),
               'leases=' || coalesce((select string_agg(l.outcome || '/' || l.epoch || '/' || l.expires_at, ',' order by l.epoch)
                             from public.job_lease l join public.job j on j.id = l.job_id where j.run_id = r.id), ''),
               'run=' || r.state)
               from public.run r where r.id = '{runId:D}'
             """);

    internal static void ShouldBeRefused(ApiAnswer answer, HttpStatusCode status, string code, string what)
    {
        answer.Status.ShouldBe(status, $"{what}: {answer.Body.GetRawText()}");
        answer.ErrorCode.ShouldBe(code, what);
    }
}
