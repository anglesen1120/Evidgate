using System.Net;
using System.Security.Cryptography;
using System.Text;
using Isolation.Tests.Api;
using Npgsql;

namespace Isolation.Tests.RedTeam;

/// <summary>A report share link of the victim: its id, the one-time token and a cursor of its report's list.</summary>
public sealed record SeededShare(Guid ShareId, string Token, string ListCursor);

public partial class RedTeamFixture
{
    private SeededArtifact? _victimMarked;
    private SeededArtifact? _victimStaged;
    private SeededArtifact? _victimStagedScriptFile;
    private byte[]? _victimMarkedBytes;
    private byte[]? _victimStagedBytes;
    private SeededShare? _victimShare;
    private Guid _attackerSecondReport;

    /// <summary>A second report of the attacker's <c>web</c> project, for swapping links between two reports.</summary>
    public Guid AttackerSecondReportId => _attackerSecondReport == Guid.Empty ? throw NotStarted() : _attackerSecondReport;

    /// <summary>A ready victim report whose bytes carry the victim's marker, so a leak of them is told apart.</summary>
    public SeededArtifact VictimMarked => _victimMarked ?? throw NotStarted();

    /// <summary>The bytes of <see cref="VictimMarked"/>.</summary>
    public byte[] VictimMarkedBytes => _victimMarkedBytes ?? throw NotStarted();

    /// <summary>A victim artifact still awaiting its upload: its row says so and its bytes sit at the staging key.</summary>
    public SeededArtifact VictimStaged => _victimStaged ?? throw NotStarted();

    /// <summary>The bytes staged for <see cref="VictimStaged"/>.</summary>
    public byte[] VictimStagedBytes => _victimStagedBytes ?? throw NotStarted();

    /// <summary>
    /// A victim page file of a generated script still awaiting its upload, with <see cref="VictimStagedBytes"/> at its
    /// staging key and nothing at its final key.
    /// </summary>
    public SeededArtifact VictimStagedScriptFile => _victimStagedScriptFile ?? throw NotStarted();

    /// <summary>A live share link of the victim's report, issued through the API so its token is real.</summary>
    public SeededShare VictimShare => _victimShare ?? throw NotStarted();

    /// <summary>The staging key of an upload: the one place a client may write, derived from the org and the id.</summary>
    public static string StagingKeyOf(Guid org, Guid artifact) => $"pending/{org:D}/{artifact:D}";

    /// <summary>The rows the file, viewer and share link probes need, seeded before the victim snapshot.</summary>
    protected virtual async Task SeedFilesAsync(CancellationToken cancellationToken)
    {
        await using var db = await OpenSuperuserAsync().ConfigureAwait(false);

        _victimMarkedBytes = Encoding.UTF8.GetBytes(
            $"<!doctype html><title>report</title><p>{Canary.Token} held by the victim only</p>");
        _victimMarked = await SeedArtifactAsync(
            db, VictimOrg.Id, VictimProject, "raw_report", "text/html", _victimMarkedBytes, "ready", cancellationToken)
            .ConfigureAwait(false);

        // The row is the upload's minted one: its object goes to the staging key, and nothing is at the final key.
        _victimStagedBytes = Encoding.UTF8.GetBytes($"staged for {Canary.Token}, not yet verified");
        _victimStaged = await SeedArtifactAsync(
            db, VictimOrg.Id, VictimProject, "raw_report", "text/html", _victimStagedBytes, "pending_upload", cancellationToken)
            .ConfigureAwait(false);
        await Store.DeleteAsync(_victimStaged.ObjectKey).ConfigureAwait(false);
        await Store.PutAsync(StagingKeyOf(VictimOrg.Id, _victimStaged.Id), _victimStagedBytes).ConfigureAwait(false);
        _victimStagedScriptFile = await SeedStagedScriptFileAsync(db, _victimStagedBytes, cancellationToken)
            .ConfigureAwait(false);

        _victimShare = await SeedShareAsync().ConfigureAwait(false);
        (_attackerSecondReport, _, _, _) = await ReportReadSeed.SeedAsync(
            OwnerConnectionString, Attacker.Id, HomeProject.Id, HomeProject.AuthoringRequirementId, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<SeededArtifact> SeedStagedScriptFileAsync(
        NpgsqlConnection db, byte[] bytes, CancellationToken cancellationToken)
    {
        var id = Guid.CreateVersion7();
        var script = VictimProject.GeneratedScriptIds[0];
        var objectKey = $"org/{VictimOrg.Id:D}/project/{VictimProject.Id:D}/script/{script:D}/{id:D}";

        await ExecuteAsync(
            db,
            """
            insert into public.artifact (id, org_id, project_id, generated_script_id, script_step_nos, kind, object_key,
              media_type, checksum, sensitivity, scan_state, state, bytes, owner_credential_id)
            values (@id, @org, @project, @script, '{1}'::smallint[], 'a11y_snapshot', @object_key, 'application/json',
              @checksum, 'sensitive', 'pending', 'pending_upload', @bytes, @owner)
            """,
            cancellationToken,
            ("id", id),
            ("org", VictimOrg.Id),
            ("project", VictimProject.Id),
            ("script", script),
            ("object_key", objectKey),
            ("checksum", "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes))),
            ("bytes", (long)bytes.Length),
            ("owner", $"user:{VictimOrg.Admin.UserId:D}")).ConfigureAwait(false);
        await Store.PutAsync(StagingKeyOf(VictimOrg.Id, id), bytes).ConfigureAwait(false);

        return new SeededArtifact(id, VictimOrg.Id, VictimProject.Id, objectKey);
    }

    private async Task<SeededShare> SeedShareAsync()
    {
        using var admin = Factory.MemberClient(VictimOrg.Admin, VictimOrg.Id);
        var path = $"/v1/projects/{VictimProject.Id}/authoring/reports/{VictimProject.ReportId}/shares";
        var issued = await SendJsonAsync(admin, HttpMethod.Post, path, new { }, HttpStatusCode.Created).ConfigureAwait(false);

        // The seeded report already holds two links, so a one-row page always has a next cursor.
        var page = await SendJsonAsync(admin, HttpMethod.Get, path + "?limit=1", null, HttpStatusCode.OK).ConfigureAwait(false);
        var cursor = page.GetProperty("next_cursor").GetString()
            ?? throw new InvalidOperationException("the victim's share list has no second page");

        return new SeededShare(issued.GetProperty("share_id").GetGuid(), issued.GetProperty("token").GetString()!, cursor);
    }
}
