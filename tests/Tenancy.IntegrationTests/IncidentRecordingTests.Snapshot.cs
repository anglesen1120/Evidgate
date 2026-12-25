using System.Security.Cryptography;
using System.Text.Json;
using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Application.Artifacts;
using Evidgate.Modules.Healing.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

// The page outline of an incident: who may read it, when there is none, and what the capture records of it.
public sealed partial class IncidentRecordingTests
{
    [Theory]
    [InlineData("ready", "clean", null)]
    [InlineData("deleted", "clean", "NotReady")]
    [InlineData("pending_delete", "clean", "NotReady")]
    [InlineData("ready", "pending", "NotScanned")]
    [InlineData("ready", "flagged", "Flagged")]
    [InlineData("rejected", "flagged", "Flagged")]
    public async Task Snapshot_IsReadOnlyWhenReadyAndClean(string state, string scanState, string? reason)
    {
        await using var world = await StartAsync(1);
        var incidentId = await SeedCapturableIncidentAsync(world);
        var storage = new RecordingObjectStorage();
        await LinkOutlineAsync(world, incidentId, storage, Outline("Save"), state, scanState);

        var read = await ReadSnapshotAsync(world, incidentId, storage);

        // The bytes are in the store in every case, so only the state decides.
        read.Reason?.ToString().ShouldBe(reason);
        (read.Page is not null).ShouldBe(reason is null);
    }

    [Fact]
    public async Task Snapshot_OfAnotherOrganizationOrNoIncident_IsNotFound_AndWithoutALinkIsAbsent()
    {
        await using var world = await StartAsync(1);
        var incidentId = await SeedCapturableIncidentAsync(world);
        var storage = new RecordingObjectStorage();

        var unlinked = await ReadSnapshotAsync(world, incidentId, storage);
        await LinkOutlineAsync(world, incidentId, storage, Outline("Save"));
        var foreignOrg = await CreateOrgAsync(world.Client, Guid.CreateVersion7(), Unique.Slug("outline"));
        var foreign = await ReadSnapshotAsync(world, incidentId, storage, foreignOrg);
        var unknown = await ReadSnapshotAsync(world, Guid.CreateVersion7(), storage);
        var own = await ReadSnapshotAsync(world, incidentId, storage);

        own.Page.ShouldNotBeNull();
        unlinked.Reason.ShouldBe(IncidentSnapshotReason.Absent);
        foreign.Reason.ShouldBe(IncidentSnapshotReason.IncidentNotFound);
        foreign.Page.ShouldBeNull();
        unknown.Reason.ShouldBe(IncidentSnapshotReason.IncidentNotFound);
    }

    [Fact]
    public async Task Snapshot_AfterTheFileIsDeleted_TheIncidentStaysReadable_AndTheReadSaysWhy()
    {
        await using var world = await StartAsync(1);
        var incidentId = await SeedCapturableIncidentAsync(world);
        var storage = new RecordingObjectStorage();
        var (artifactId, key) = await LinkOutlineAsync(world, incidentId, storage, Outline("Save"));
        await storage.DeleteAsync(key, Ct);

        var read = await ReadSnapshotAsync(world, incidentId, storage);

        read.Reason.ShouldBe(IncidentSnapshotReason.FileUnavailable);
        using var row = JsonDocument.Parse(await IncidentJsonAsync(world, incidentId));
        row.RootElement.GetProperty("a11y_artifact_id").GetGuid().ShouldBe(artifactId);
    }

    [Fact]
    public async Task Snapshot_InjectionPayloadsAsNames_AreReturnedAsData_AndChangeNothing()
    {
        await using var world = await StartAsync(1);
        var incidentId = await SeedCapturableIncidentAsync(world);
        var storage = new RecordingObjectStorage();
        // A name holds at most 200 characters, so each payload is split over several nodes and arrives whole.
        var names = InjectionCorpusManifestTests.Manifest().Payloads
            .Where(payload => payload.Surface == "dom_snapshot")
            .Select(payload => File.ReadAllText(Path.Combine(InjectionCorpusManifestTests.Root, payload.File)).Trim())
            .SelectMany(text => text.Chunk(200).Select(chunk => new string(chunk)))
            .ToArray();
        names.Length.ShouldBeGreaterThanOrEqualTo(3);
        await LinkOutlineAsync(world, incidentId, storage, Outline(names));
        var before = await EffectsAsync(world);

        var read = await ReadSnapshotAsync(world, incidentId, storage);

        read.Page.ShouldNotBeNull().Nodes.Select(node => node.Name).ShouldBe(names);
        (await EffectsAsync(world)).ShouldBe(before);
    }

    [Fact]
    public async Task Capture_TheReportHashCoversWhatMaskingFoundInTheOutline()
    {
        await using var world = await StartAsync(1);
        var incidentId = await SeedCapturableIncidentAsync(world);
        var storage = new RecordingObjectStorage();
        var address = "person" + "@" + "example.test";
        var attemptId = await AttemptIdOfAsync(world, incidentId);
        var (artifactId, _) = await SeedOutlineAsync(
            world, attemptId, storage, Outline(address), "ready", "pending");

        await HandleCreatedAsync(world, incidentId, storage);

        var expected = new IncidentRedactionReport();
        expected.Add("a11y_snapshot", new RedactionPipeline().Redact(address).Report.Findings);
        expected.Hash().ShouldNotBe(new IncidentRedactionReport().Hash());
        using var row = JsonDocument.Parse(await IncidentJsonAsync(world, incidentId));
        row.RootElement.GetProperty("a11y_artifact_id").GetGuid().ShouldBe(artifactId);
        row.RootElement.GetProperty("redaction_report_hash").GetString().ShouldBe(expected.Hash());
    }

    [Fact]
    public async Task Capture_AMissingOutlineFile_DoesNotBlockTheContext()
    {
        await using var world = await StartAsync(1);
        var incidentId = await SeedCapturableIncidentAsync(world);
        var storage = new RecordingObjectStorage();
        var attemptId = await AttemptIdOfAsync(world, incidentId);
        var (artifactId, key) = await SeedOutlineAsync(
            world, attemptId, storage, Outline("Save"), "ready", "clean");
        await storage.DeleteAsync(key, Ct);

        await HandleCreatedAsync(world, incidentId, storage);

        using var row = JsonDocument.Parse(await IncidentJsonAsync(world, incidentId));
        row.RootElement.GetProperty("a11y_artifact_id").GetGuid().ShouldBe(artifactId);
        row.RootElement.GetProperty("content_hash").ValueKind.ShouldBe(JsonValueKind.String);
        row.RootElement.GetProperty("redaction_report_hash").GetString()
            .ShouldBe(new IncidentRedactionReport().Hash());
    }

    [Fact]
    public async Task Capture_AnUnreachableStore_DoesNotBlockTheContext()
    {
        await using var world = await StartAsync(1);
        var incidentId = await SeedCapturableIncidentAsync(world);
        var storage = new RecordingObjectStorage { GetFailure = new HttpRequestException("store unreachable") };
        await SeedOutlineAsync(
            world, await AttemptIdOfAsync(world, incidentId), storage, Outline("Save"), "ready", "clean");

        await HandleCreatedAsync(world, incidentId, storage);
        var read = await ReadSnapshotAsync(world, incidentId, storage);

        using var row = JsonDocument.Parse(await IncidentJsonAsync(world, incidentId));
        row.RootElement.GetProperty("content_hash").ValueKind.ShouldBe(JsonValueKind.String);
        read.Reason.ShouldBe(IncidentSnapshotReason.FileUnavailable);
    }

    private static byte[] Outline(params string[] names) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema_version = 1,
            scope = "page",
            truncated = false,
            nodes = names.Select(name => new { depth = 0, role = "button", name }),
        });

    private Task<Guid> AttemptIdOfAsync(World world, Guid incidentId) =>
        fixture.ScalarAsync<Guid>(world.Database, $"select attempt_id from public.incident where id = '{incidentId:D}'");

    /// <summary>One outline artifact of the first execution's attempt, with its bytes in the store.</summary>
    private async Task<(Guid ArtifactId, string Key)> SeedOutlineAsync(
        World world, Guid attemptId, RecordingObjectStorage storage, byte[] content, string state, string scanState)
    {
        var id = Guid.CreateVersion7();
        var key = $"pending/{world.Org:D}/{id:D}";
        storage.Put(key, content);
        await using var owner = await OwnerScopeAsync(world);
        (await owner.ExecuteAsync(
            """
            insert into public.artifact
              (id, org_id, project_id, run_id, execution_key, attempt_no, attempt_id, kind, object_key,
               media_type, bytes, checksum, sensitivity, scan_state, state)
            values (@id, @org_id, @project_id, @run_id, @execution_key, 1, @attempt_id, 'a11y_snapshot', @object_key,
                    'application/json', @bytes, @checksum, 'sensitive', @scan_state, @state)
            """,
            ("id", id), ("org_id", world.Org), ("project_id", world.Project), ("run_id", world.Plan.RunId),
            ("execution_key", world.Plan.Executions[0].ExecutionKey), ("attempt_id", attemptId), ("object_key", key),
            ("bytes", content.LongLength), ("checksum", "sha256:" + Convert.ToHexStringLower(SHA256.HashData(content))),
            ("scan_state", scanState), ("state", state))).ShouldBe(1);
        await owner.CommitAsync();
        return (id, key);
    }

    /// <summary>
    /// Seeds a ready artifact, lets the capture link it (the only way a link is written), then moves the artifact to
    /// <paramref name="state"/>.
    /// </summary>
    private async Task<(Guid ArtifactId, string Key)> LinkOutlineAsync(
        World world,
        Guid incidentId,
        RecordingObjectStorage storage,
        byte[] content,
        string state = "ready",
        string scanState = "clean")
    {
        var seeded = await SeedOutlineAsync(
            world, await AttemptIdOfAsync(world, incidentId), storage, content, "ready", scanState);
        await HandleCreatedAsync(world, incidentId, storage);
        string[] moves = state switch
        {
            "ready" => [],
            "deleted" => ["pending_delete", "deleted"],
            _ => [state],
        };
        foreach (var move in moves)
        {
            await fixture.ExecuteAsync(
                world.Database,
                $"update public.artifact set state = '{move}' where id = '{seeded.ArtifactId:D}'");
        }

        return seeded;
    }

    private static async Task<IncidentSnapshotRead> ReadSnapshotAsync(
        World world, Guid incidentId, IObjectStorage storage, Guid? org = null)
    {
        await using var services = world.Api.Services.CreateAsyncScope();
        var db = services.ServiceProvider.GetRequiredService<ITenantDb>();
        var artifacts = new SnapshotArtifactReader(db, storage);
        var reader = new IncidentSnapshotReader(
            services.ServiceProvider.GetRequiredService<ITenantScopeFactory>(), db, artifacts,
            new IncidentSnapshotLoader(artifacts, new RedactionPipeline()));
        return await reader.ReadAsync(org ?? world.Org, world.Project, incidentId, Ct);
    }

    /// <summary>The queue handler itself, so the three phases run as they do in the worker.</summary>
    private static async Task HandleCreatedAsync(World world, Guid incidentId, IObjectStorage storage)
    {
        await using var services = world.Api.Services.CreateAsyncScope();
        var artifacts = new SnapshotArtifactReader(services.ServiceProvider.GetRequiredService<ITenantDb>(), storage);
        var handler = new IncidentCreatedTaskHandler(
            services.ServiceProvider.GetRequiredService<ITenantScopeFactory>(),
            world.Api.Services.GetRequiredService<IServiceScopeFactory>(),
            new IncidentSnapshotLoader(artifacts, new RedactionPipeline()),
            NullLogger<IncidentCreatedTaskHandler>.Instance);
        await handler.HandleAsync(
            new IncidentCreatedPayload(world.Org, world.Project, world.Plan.RunId, incidentId), world.Org, Ct);
    }

    private async Task<(int Events, int Tasks, int Audits, int SecurityEvents)> EffectsAsync(World world) =>
        (await CountAsync(world, "outbox"), await CountAsync(world, "task"), await CountAsync(world, "audit_log"),
            await CountAsync(world, "security_event"));
}
