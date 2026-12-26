using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Pipeline.Agents;
using Isolation.Tests.Api;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Isolation.Tests.RedTeam;

/// <summary>One job held under a live lease, with the run, shard and pending upload that go with it.</summary>
public sealed record MachineJob(
    Guid OrgId,
    Guid ProjectId,
    Guid RunId,
    Guid JobId,
    Guid LeaseId,
    int Epoch,
    string ShardId,
    int ShardIndex,
    string ExecutionKey,
    string ManifestHash,
    Guid ScriptId,
    string ContentHash,
    Guid ArtifactId,
    string ObjectKey);

/// <summary>An enrolled self-hosted agent: its key signs the assertion the token exchange takes.</summary>
public sealed record AgentSeed(Guid IdentityId, ECDsa Key, MachineJob Job);

/// <summary>An enrolled platform worker and the hosted job it holds in one org.</summary>
public sealed record HostedSeed(Guid WorkerId, ECDsa Key, MachineJob Job);

/// <summary>The machine credentials one org owns, each with a job it really holds.</summary>
public sealed record MachineOrg(AgentSeed Agent, HostedSeed Hosted);

/// <summary>The rows of both orgs the machine-token probes need.</summary>
public sealed record MachineWorld(MachineOrg Attacker, MachineOrg Victim);

/// <summary>Mints the three machine tokens the way the product does.</summary>
public static class MachineCredentials
{
    private const string AgentAudience = "urn:evidgate:agents:token";
    private const string WorkerAudience = "urn:evidgate:hosted-workers:token";

    /// <summary>The agent token of <paramref name="agent"/>, from the real exchange.</summary>
    public static Task<string> AgentAsync(RedTeamFixture red, AgentSeed agent) =>
        ExchangeAsync(red, "/v1/agents/token", agent.Key, agent.IdentityId, AgentAudience);

    /// <summary>The hosted worker token of <paramref name="hosted"/>, from the real exchange.</summary>
    public static Task<string> WorkerAsync(RedTeamFixture red, HostedSeed hosted) =>
        ExchangeAsync(red, "/v1/hosted-workers/token", hosted.Key, hosted.WorkerId, WorkerAudience);

    /// <summary>The job token the claim hands a worker, issued for the job <paramref name="hosted"/> holds.</summary>
    public static string HostedJob(RedTeamFixture red, HostedSeed hosted)
    {
        ArgumentNullException.ThrowIfNull(red);
        ArgumentNullException.ThrowIfNull(hosted);

        using var scope = red.Factory.Services.CreateScope();
        var job = hosted.Job;
        return scope.ServiceProvider.GetRequiredService<IHostedJobTokenIssuer>().Issue(
            job.OrgId,
            hosted.WorkerId,
            new HostedJobBinding(job.ProjectId, job.RunId, job.JobId, job.Epoch, job.ScriptId, job.ContentHash),
            DateTimeOffset.UtcNow.AddMinutes(10));
    }

    private static async Task<string> ExchangeAsync(RedTeamFixture red, string url, ECDsa key, Guid subject, string audience)
    {
        using var client = red.Factory.AnonymousClient();
        var answer = await RedTeamFixture.SendJsonAsync(
            client, HttpMethod.Post, url, new { assertion = SignAssertion(key, subject, audience) }, HttpStatusCode.OK)
            .ConfigureAwait(false);
        return answer.GetProperty("token").GetString()!;
    }

    // ES256 over P-256 in the fixed-width form a JWT carries; the exchange accepts one assertion per jti.
    private static string SignAssertion(ECDsa key, Guid subject, string audience)
    {
        var issued = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var input = Segment(new { alg = "ES256", typ = "JWT" }) + "." + Segment(new
        {
            iss = subject.ToString("D"),
            sub = subject.ToString("D"),
            aud = audience,
            jti = Guid.CreateVersion7().ToString("D"),
            iat = issued,
            exp = issued + 60,
        });
        var signature = key.SignData(
            Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return input + "." + Base64Url(signature);
    }

    private static string Segment(object value) => Base64Url(JsonSerializer.SerializeToUtf8Bytes(value));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>Seeds one agent and one hosted worker per org, each holding one job, before the victim snapshot.</summary>
internal static class MachineSeeding
{
    private const string SpecHash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    // The world's pool carries an empty document, which a claim refuses to read before it looks for any job.
    private const string Capability =
        """
        {"protocol":{"major":1,"minor":0},"engine":{"family":"playwright","version":"1.50.0"},"platforms":["linux"],
         "supports":{"discovery":true,"step_events":true,"retry":true,"cancel":true},"mode":"full"}
        """;

    /// <summary>Both orgs' machines. A hosted job is never queued, so no worker can claim one by accident.</summary>
    internal static async Task<MachineWorld> SeedAsync(RedTeamFixture red, CancellationToken cancellationToken)
    {
        await using var db = await red.OpenSuperuserAsync().ConfigureAwait(false);
        var operatorId = Guid.CreateVersion7();
        await RedTeamFixture.ExecuteAsync(
            db,
            "insert into public.platform_operator (id, issuer, subject) values (@id, 'https://idp.example.test', @subject)",
            cancellationToken,
            ("id", operatorId), ("subject", operatorId.ToString("D"))).ConfigureAwait(false);

        // While hosted execution is stopped a hosted job's heartbeat cancels it, so the probes run with it open.
        await RedTeamFixture.ExecuteAsync(
            db,
            "insert into public.hosted_execution_switch (scope, is_open, reason, set_by) values ('platform', true, 'redteam', @id)",
            cancellationToken,
            ("id", operatorId)).ConfigureAwait(false);

        // The attacker's own probes write events, so its jobs run in runs nothing else reads.
        var mine = (await NewRunAsync(red, 0).ConfigureAwait(false), await NewRunAsync(red, 1).ConfigureAwait(false));
        var theirs = (red.VictimOrg.Projects[0].RunIds[1], red.VictimOrg.Projects[1].RunIds[1]);
        var attacker = await SeedOrgAsync(red, db, red.Attacker, mine, operatorId, cancellationToken).ConfigureAwait(false);
        var victim = await SeedOrgAsync(red, db, red.VictimOrg, theirs, operatorId, cancellationToken).ConfigureAwait(false);
        return new MachineWorld(attacker, victim);
    }

    private static async Task<Guid> NewRunAsync(RedTeamFixture red, int project)
    {
        var target = red.Attacker.Projects[project];
        using var client = red.AttackerClient();
        var created = await RedTeamFixture.SendJsonAsync(
            client, HttpMethod.Post, $"/v1/projects/{target.Id:D}/runs", new { manifest_id = target.ManifestId },
            HttpStatusCode.Created).ConfigureAwait(false);
        return created.GetProperty("run_id").GetGuid();
    }

    /// <summary>
    /// Puts the attacker's leases back an hour out: a heartbeat cuts a lease to the lease length, and a probe
    /// that runs minutes later must still find its own job live.
    /// </summary>
    internal static Task RenewAttackerLeasesAsync(RedTeamFixture red, CancellationToken cancellationToken)
    {
        var mine = red.Machines.Attacker;
        return RenewAsync(red, [mine.Agent.Job.LeaseId, mine.Hosted.Job.LeaseId], cancellationToken);
    }

    private static async Task RenewAsync(RedTeamFixture red, Guid[] leases, CancellationToken cancellationToken)
    {
        await using var db = await red.OpenSuperuserAsync().ConfigureAwait(false);
        await RedTeamFixture.ExecuteAsync(
            db,
            "update public.job_lease set expires_at = now() + interval '1 hour' where id = any(@leases)",
            cancellationToken,
            ("leases", leases)).ConfigureAwait(false);
    }

    private static async Task<MachineOrg> SeedOrgAsync(
        RedTeamFixture red,
        NpgsqlConnection db,
        IsolationOrg org,
        (Guid Agent, Guid Hosted) runs,
        Guid operatorId,
        CancellationToken cancellationToken)
    {
        var agentKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var workerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var agentId = Guid.CreateVersion7();
        var workerId = Guid.CreateVersion7();
        await RedTeamFixture.ExecuteAsync(
            db,
            """
            update public.agent_pool set capability = cast(@capability as jsonb) where org_id = @org and id = @pool;
            insert into public.service_identity (id, org_id, pool_id, name, public_key, expires_at, created_by)
            values (@agent, @org, @pool, 'rt-agent-' || substr(replace(cast(@agent as text), '-', ''), 20),
                    @agent_key, now() + interval '30 days', @creator);
            insert into public.hosted_worker (id, name, public_key, expires_at, created_by)
            values (@worker, 'rt-worker-' || substr(replace(cast(@worker as text), '-', ''), 20),
                    @worker_key, now() + interval '30 days', @operator)
            """,
            cancellationToken,
            ("agent", agentId), ("org", org.Id), ("pool", org.AgentPoolId), ("agent_key", agentKey.ExportSubjectPublicKeyInfo()),
            ("creator", org.Admin.MembershipId), ("worker", workerId), ("worker_key", workerKey.ExportSubjectPublicKeyInfo()),
            ("operator", operatorId), ("capability", Capability)).ConfigureAwait(false);

        // The agent's job is in the first project and the hosted one in the second.
        var agentJob = await SeedJobAsync(db, org, (org.Projects[0], runs.Agent), (agentId, null), cancellationToken)
            .ConfigureAwait(false);
        var hostedJob = await SeedJobAsync(db, org, (org.Projects[1], runs.Hosted), (null, workerId), cancellationToken)
            .ConfigureAwait(false);
        var agent = new AgentSeed(agentId, agentKey, agentJob);
        var hosted = new HostedSeed(workerId, workerKey, hostedJob);

        // The upload comes from the product's own route, so the pending file is the one a real holder would own.
        var (agentFile, agentKeyName) = await UploadAsync(
            red, await MachineCredentials.AgentAsync(red, agent).ConfigureAwait(false), agentJob).ConfigureAwait(false);
        var (hostedFile, hostedKeyName) = await UploadAsync(
            red, MachineCredentials.HostedJob(red, hosted), hostedJob).ConfigureAwait(false);
        return new MachineOrg(
            agent with { Job = agentJob with { ArtifactId = agentFile, ObjectKey = agentKeyName } },
            hosted with { Job = hostedJob with { ArtifactId = hostedFile, ObjectKey = hostedKeyName } });
    }

    // One leased job (epoch 1) of the run: its slot, its planned execution and its active lease.
    private static async Task<MachineJob> SeedJobAsync(
        NpgsqlConnection db,
        IsolationOrg org,
        (IsolationProject Project, Guid Run) target,
        (Guid? Identity, Guid? Worker) holder,
        CancellationToken cancellationToken)
    {
        var (project, run) = target;
        var (executionKey, shard) = await PlannedAsync(db, org.Id, run, cancellationToken).ConfigureAwait(false);
        var shardIndex = int.Parse(shard["shard-".Length..], System.Globalization.CultureInfo.InvariantCulture);
        var manifestHash = await ScalarAsync(
            db,
            """
            select m.manifest_hash from public.manifest m
              join public.run r on r.org_id = m.org_id and r.manifest_id = m.id
             where r.org_id = @org and r.id = @run
            """,
            cancellationToken, ("org", org.Id), ("run", run)).ConfigureAwait(false);
        var contentHash = await ScalarAsync(
            db,
            "select content_hash from public.script_revision where org_id = @org and project_id = @project and script_id = @script limit 1",
            cancellationToken, ("org", org.Id), ("project", project.Id), ("script", project.ApprovedScriptId)).ConfigureAwait(false);

        var job = Guid.CreateVersion7();
        var lease = Guid.CreateVersion7();
        var hosted = holder.Worker is not null;
        await RedTeamFixture.ExecuteAsync(
            db,
            """
            insert into public.producer_slot (id, org_id, run_id, shard_index, producer_id)
            values (uuidv7(), @org, @run, @shard_index, @shard) on conflict do nothing;
            insert into public.job
                (id, org_id, run_id, shard_id, pool_id, capability_requirement, job_spec_hash, side_effecting,
                 run_namespace, queue_timeout_at, attempt_count, executor)
            values (@job, @org, @run, @shard, @pool, '{}'::jsonb, @spec_hash, true, 'rt-' || replace(cast(@job as text), '-', ''),
                    now() + interval '1 day', 1, @executor);
            update public.job set state = 'leased', epoch = 1, execution_timeout_at = now() + interval '1 day' where id = @job;
            insert into public.job_lease
                (id, org_id, job_id, service_identity_id, hosted_worker_id, claim_key, epoch, leased_at, heartbeat_at, expires_at)
            values (@lease, @org, @job, @identity, @worker, @claim, 1, now(), now(), now() + interval '1 day')
            """,
            cancellationToken,
            ("org", org.Id), ("run", run), ("shard_index", shardIndex), ("shard", shard), ("job", job), ("lease", lease),
            ("pool", hosted ? DBNull.Value : org.AgentPoolId), ("spec_hash", SpecHash),
            ("executor", hosted ? "hosted" : "agent"),
            ("identity", (object?)holder.Identity ?? DBNull.Value), ("worker", (object?)holder.Worker ?? DBNull.Value),
            ("claim", hosted ? "rt-" + job.ToString("N") : DBNull.Value)).ConfigureAwait(false);

        return new MachineJob(
            org.Id, project.Id, run, job, lease, 1, shard, shardIndex, executionKey, manifestHash,
            project.ApprovedScriptId, contentHash, Guid.Empty, string.Empty);
    }

    private static async Task<(Guid Artifact, string ObjectKey)> UploadAsync(
        RedTeamFixture red, string token, MachineJob job)
    {
        using var client = red.Factory.ServiceClient(token);
        var answer = await RedTeamFixture.SendJsonAsync(
            client, HttpMethod.Post, "/v1/artifacts/upload-url", MachineRoutes.UploadBody(MachineIds.Of(job)),
            HttpStatusCode.OK).ConfigureAwait(false);
        return (answer.GetProperty("artifact_id").GetGuid(), answer.GetProperty("object_key").GetString()!);
    }

    private static async Task<(string ExecutionKey, string Shard)> PlannedAsync(
        NpgsqlConnection db, Guid org, Guid run, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "select execution_key, shard_id from public.planned_execution where org_id = @org and run_id = @run order by execution_key limit 1",
            db);
        command.Parameters.AddWithValue("org", org);
        command.Parameters.AddWithValue("run", run);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException($"run {run} of org {org} has no planned execution to hold a job for");
        }

        return (reader.GetString(0), reader.GetString(1));
    }

    private static async Task<string> ScalarAsync(
        NpgsqlConnection db, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, db);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (string)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("the seed read found no row: " + sql));
    }
}
