using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class ApiTokenBearerTests
{
    private const string SeededExecutionKey =
        "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string SeededChecksum =
        "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private sealed record RouteIds(Guid Artifact, Guid Run, Guid Report, Guid Release, Guid Environment);

    private async Task<(Guid Artifact, Guid Report)> SeedReportArtifactAsync(Guid org, Guid project, Guid run)
    {
        var artifact = Guid.CreateVersion7();
        var report = Guid.CreateVersion7();
        var objectKey = $"org/{org:D}/project/{project:D}/run/{run:D}/attempt/{SeededExecutionKey}/1/{artifact:D}";
        await _fixture.ExecuteAsync(
            _database,
            $"""
            insert into public.artifact
              (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key,
               media_type, checksum, sensitivity, scan_state, state, bytes)
            values ('{artifact:D}', '{org:D}', '{project:D}', '{run:D}', '{SeededExecutionKey}', 1,
                    'raw_report', '{objectKey}', 'application/xml', '{SeededChecksum}', 'normal',
                    'clean', 'ready', 1024);
            insert into public.raw_report
              (id, org_id, run_id, artifact_id, producer_kind, parser_id, parser_version, outcome, reason)
            values ('{report:D}', '{org:D}', '{run:D}', '{artifact:D}', 'pytest-junitxml', null, null,
                    'unsupported', 'parser_unavailable');
            """);
        return (artifact, report);
    }

    private async Task<Guid> SeedReleaseAsync(World world, Guid project)
    {
        var id = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(
            _database,
            $"""
            insert into public.release (id, org_id, project_id, name, created_by)
            values ('{id:D}', '{world.Org:D}', '{project:D}', 'release-{id.ToString("N")[..8]}', 'probe')
            """);
        return id;
    }

    private async Task<RouteIds> SeedRouteIdsAsync(World world, Guid project)
    {
        var run = await SeedRunAsync(world, project);
        var (artifact, report) = await SeedReportArtifactAsync(world.Org, project, run);
        var release = await SeedReleaseAsync(world, project);
        var environment = await _fixture.ScalarAsync<Guid>(
            _database, $"select environment_revision_id from public.run where id = '{run:D}'");
        return new RouteIds(artifact, run, report, release, environment);
    }

    /// <summary>
    /// Every marked by-id read serves the token's own project and answers a sibling project's resource with the same
    /// 404 body as an unknown id.
    /// </summary>
    [Fact]
    public async Task MarkedByIdRoutes_ReadOwn_AndSiblingIsSame404AsUnknown()
    {
        await using var world = await StartAsync();
        var own = await SeedRouteIdsAsync(world, world.Project);
        var sibling = await SeedRouteIdsAsync(world, world.OtherProject);
        var unknown = new RouteIds(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            Guid.CreateVersion7(), Guid.CreateVersion7());
        var token = await CreateTokenAsync(world, [RunRead, DecisionRead, ArtifactRead]);

        var routes = new (string Name, Func<RouteIds, string> Path)[]
        {
            ("artifact metadata", ids => $"/v1/artifacts/{ids.Artifact:D}"),
            ("artifact download-url", ids => $"/v1/artifacts/{ids.Artifact:D}/download-url"),
            ("run artifacts", ids => $"/v1/runs/{ids.Run:D}/artifacts"),
            ("run reports", ids => $"/v1/runs/{ids.Run:D}/reports"),
            ("report comparison", ids => $"/v1/runs/{ids.Run:D}/reports/{ids.Report:D}/comparison"),
            ("environment revision", ids => $"/v1/environment-revisions/{ids.Environment:D}"),
            ("run", ids => $"/v1/runs/{ids.Run:D}"),
            ("run attempts", ids => $"/v1/runs/{ids.Run:D}/attempts"),
            ("run evidence-revisions", ids => $"/v1/runs/{ids.Run:D}/evidence-revisions"),
            ("release", ids => $"/v1/releases/{ids.Release:D}"),
            ("run decision", ids => $"/v1/runs/{ids.Run:D}/decision"),
            ("release decision", ids => $"/v1/releases/{ids.Release:D}/decision"),
        };

        foreach (var (name, path) in routes)
        {
            var accepted = await GetAsTokenAsync(world, path(own), token.Value);
            accepted.Status.ShouldBe(HttpStatusCode.OK, $"{name}: {accepted.ErrorMessage}");

            var hidden = await GetAsTokenAsync(world, path(sibling), token.Value);
            var missing = await GetAsTokenAsync(world, path(unknown), token.Value);
            hidden.Status.ShouldBe(HttpStatusCode.NotFound, $"{name}: sibling must be hidden");
            ShouldBeSameRefusal(hidden, missing);
        }
    }
}
