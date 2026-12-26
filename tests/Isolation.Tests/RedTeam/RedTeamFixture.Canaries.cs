using System.Net;
using Evidgate.Modules.Catalog.Contracts;
using Isolation.Tests.Api;
using Npgsql;

namespace Isolation.Tests.RedTeam;

/// <summary>
/// Rows only the victim org has. Every name carries <see cref="Token"/>, so one marker catches all of them.
/// The suite and the case live in the canary project; the release in <c>web</c>; the member holds <c>viewer</c>.
/// </summary>
public sealed record VictimCanary(string Token, Guid ProjectId, Guid SuiteId, Guid CaseId, Guid ReleaseId, Guid MembershipId)
{
    /// <summary>The canary project's name and slug.</summary>
    public string ProjectName => $"cnry-project-{Token}";

    /// <summary>The canary suite's name and slug.</summary>
    public string SuiteName => $"cnry-suite-{Token}";

    /// <summary>The canary case's name.</summary>
    public string CaseName => $"cnry case {Token}";

    /// <summary>The canary case's file path.</summary>
    public string CaseFilePath => $"cnry/{Token}.spec.ts";

    /// <summary>The canary release's name.</summary>
    public string ReleaseName => $"cnry release {Token}";

    /// <summary>The canary member's address.</summary>
    public string MemberEmail => $"cnry-{Token}@example.test";
}

public partial class RedTeamFixture
{
    private VictimCanary? _canary;

    /// <summary>The victim-only rows.</summary>
    public VictimCanary Canary => _canary ?? throw NotStarted();

    private async Task SeedCanariesAsync(NpgsqlConnection db, CancellationToken cancellationToken)
    {
        var canary = new VictimCanary(Guid.NewGuid().ToString("N")[..12], default, default, default, default, default);
        using var admin = Factory.MemberClient(VictimOrg.Admin, VictimOrg.Id);

        var project = (await SendJsonAsync(
            admin,
            HttpMethod.Post,
            $"/v1/orgs/{VictimOrg.Id}/projects",
            new { name = canary.ProjectName, slug = canary.ProjectName },
            HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("id").GetGuid();
        var suite = (await SendJsonAsync(
            admin,
            HttpMethod.Post,
            $"/v1/projects/{project}/suites",
            new { name = canary.SuiteName, slug = canary.SuiteName },
            HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("id").GetGuid();
        var release = (await SendJsonAsync(
            admin,
            HttpMethod.Post,
            $"/v1/projects/{VictimProject.Id}/releases",
            new
            {
                name = canary.ReleaseName,
                state = "active",
                components = new[]
                {
                    new { component_key = "web", digest = "sha256:" + new string('a', 64), environment_revision_id = VictimProject.EnvironmentRevisionId },
                },
            },
            HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("release_id").GetGuid();

        // In the canary project: a tree sync elsewhere would mark the mirrored cases missing.
        await IsolationWorld.RegisterFilesAsync(
            Factory.Services,
            VictimOrg.Id,
            project,
            "ddddddd4444444",
            [new SourceFile(canary.CaseFilePath, $"// evidgate.id: {Guid.CreateVersion7()}\ntest('{canary.CaseName}', () => {{}});", "playwright", "typescript")],
            cancellationToken).ConfigureAwait(false);

        _canary = canary with { ProjectId = project, SuiteId = suite, ReleaseId = release };
        _canary = await SeedCanaryMemberAsync(db, _canary, cancellationToken).ConfigureAwait(false);
    }

    private async Task<VictimCanary> SeedCanaryMemberAsync(
        NpgsqlConnection db, VictimCanary canary, CancellationToken cancellationToken)
    {
        var user = Guid.CreateVersion7();
        var membership = Guid.CreateVersion7();
        await using var batch = new NpgsqlBatch(db);
        Add("""insert into public."user" (id, email) values ($1, $2)""", user, canary.MemberEmail);
        Add(
            "insert into public.membership (id, org_id, user_id, invited_email, status) values ($1, $2, $3, $4, 'active')",
            membership,
            VictimOrg.Id,
            user,
            canary.MemberEmail);
        Add(
            """
            insert into public.membership_role (id, org_id, membership_id, role_id)
            select gen_random_uuid(), $1, $2, r.id from public.role r where r.code = 'viewer' and r.org_id is null
            """,
            VictimOrg.Id,
            membership);
        await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await using var command = new NpgsqlCommand(
            "select id from public.test_case where org_id = $1 and project_id = $2", db);
        command.Parameters.Add(new NpgsqlParameter { Value = VictimOrg.Id });
        command.Parameters.Add(new NpgsqlParameter { Value = canary.ProjectId });
        var caseId = (Guid)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;

        return canary with { CaseId = caseId, MembershipId = membership };

        void Add(string sql, params object[] values)
        {
            var statement = new NpgsqlBatchCommand(sql);
            foreach (var value in values)
            {
                statement.Parameters.Add(new NpgsqlParameter { Value = value });
            }

            batch.BatchCommands.Add(statement);
        }
    }
}
