using System.IO.Compression;
using System.Security.Cryptography;
using Isolation.Tests.Api;
using Npgsql;

namespace Isolation.Tests.RedTeam;

/// <summary>One seeded artifact row and its object key.</summary>
public sealed record SeededArtifact(Guid Id, Guid OrgId, Guid ProjectId, string ObjectKey);

/// <summary>The two viewable files of one org's <c>web</c> project.</summary>
public sealed record SeededFiles(SeededArtifact Report, SeededArtifact Trace);

public partial class RedTeamFixture
{
    private SeededFiles? _attackerFiles;
    private SeededFiles? _victimFiles;
    private SeededArtifact? _victimPendingDelete;
    private SeededArtifact? _victimDeleted;

    /// <summary>The bytes of both orgs' HTML report.</summary>
    internal static readonly byte[] ReportBytes =
        "<!doctype html><title>report</title><p>the same bytes in both organizations</p>"u8.ToArray();

    /// <summary>The bytes of both orgs' trace zip.</summary>
    internal static readonly byte[] TraceBytes = BuildTrace();

    /// <summary>The attacker's ready, scan-clean report and trace.</summary>
    public SeededFiles AttackerFiles => _attackerFiles ?? throw NotStarted();

    /// <summary>The victim's ready, scan-clean report and trace, byte-identical to the attacker's.</summary>
    public SeededFiles VictimFiles => _victimFiles ?? throw NotStarted();

    /// <summary>A victim report awaiting deletion, its object still stored.</summary>
    public SeededArtifact VictimPendingDelete => _victimPendingDelete ?? throw NotStarted();

    /// <summary>A deleted victim report, with no object.</summary>
    public SeededArtifact VictimDeleted => _victimDeleted ?? throw NotStarted();

    private async Task SeedArtifactsAsync(NpgsqlConnection db, CancellationToken cancellationToken)
    {
        _attackerFiles = await SeedFilesOfAsync(db, Attacker.Id, HomeProject, cancellationToken).ConfigureAwait(false);
        _victimFiles = await SeedFilesOfAsync(db, VictimOrg.Id, VictimProject, cancellationToken).ConfigureAwait(false);
        _victimPendingDelete = await SeedArtifactAsync(
            db, VictimOrg.Id, VictimProject, "raw_report", "text/html", ReportBytes, "pending_delete", cancellationToken)
            .ConfigureAwait(false);
        _victimDeleted = await SeedArtifactAsync(
            db, VictimOrg.Id, VictimProject, "raw_report", "text/html", ReportBytes, "deleted", cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<SeededFiles> SeedFilesOfAsync(
        NpgsqlConnection db, Guid org, IsolationProject project, CancellationToken cancellationToken) => new(
            await SeedArtifactAsync(db, org, project, "raw_report", "text/html", ReportBytes, "ready", cancellationToken)
                .ConfigureAwait(false),
            await SeedArtifactAsync(db, org, project, "trace", "application/zip", TraceBytes, "ready", cancellationToken)
                .ConfigureAwait(false));

    private async Task<SeededArtifact> SeedArtifactAsync(
        NpgsqlConnection db,
        Guid org,
        IsolationProject project,
        string kind,
        string mediaType,
        byte[] bytes,
        string state,
        CancellationToken cancellationToken)
    {
        var id = Guid.CreateVersion7();
        var run = project.RunIds[0];
        var executionKey = new string('e', 64);
        var objectKey = $"org/{org:D}/project/{project.Id:D}/run/{run:D}/attempt/{executionKey}/1/{id:D}";

        await using var command = new NpgsqlCommand(
            """
            insert into public.artifact (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key,
              media_type, checksum, sensitivity, scan_state, state, bytes)
            values (@id, @org, @project, @run, @execution_key, 1, @kind, @object_key, @media_type, @checksum,
              'normal', 'clean', @state, @bytes)
            """,
            db);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("org", org);
        command.Parameters.AddWithValue("project", project.Id);
        command.Parameters.AddWithValue("run", run);
        command.Parameters.AddWithValue("execution_key", executionKey);
        command.Parameters.AddWithValue("kind", kind);
        command.Parameters.AddWithValue("object_key", objectKey);
        command.Parameters.AddWithValue("media_type", mediaType);
        command.Parameters.AddWithValue("checksum", "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes)));
        command.Parameters.AddWithValue("state", state);
        command.Parameters.AddWithValue("bytes", (long)bytes.Length);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        if (state != "deleted")
        {
            await Store.PutAsync(objectKey, bytes).ConfigureAwait(false);
        }

        return new SeededArtifact(id, org, project.Id, objectKey);
    }

    private static byte[] BuildTrace()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = new StreamWriter(zip.CreateEntry("trace.trace").Open());
            entry.Write("{\"version\":8,\"type\":\"context-options\"}\n");
        }

        return buffer.ToArray();
    }
}
