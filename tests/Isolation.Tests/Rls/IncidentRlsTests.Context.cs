using System.Globalization;
using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Isolation.Tests;

public sealed partial class IncidentRlsTests
{
    private static readonly string[] ContextAssignments =
    [
        "error_text = 'changed'",
        "error_text_truncated = true",
        "error_class = 'timeout'",
        "locator_strategy = 'css'",
        "old_locator = '@x'",
        "old_locator_name = 'x'",
        "locator_action = 'click'",
        "suite_revision_id = null",
        "environment_revision_id = null",
        "dom_artifact_id = gen_random_uuid()",
        "a11y_artifact_id = gen_random_uuid()",
        "trace_artifact_id = gen_random_uuid()",
        "content_hash = 'sha256:' || repeat('d', 64)",
        "redaction_report_hash = 'sha256:' || repeat('d', 64)",
        "context_missing = '[\"locator_absent\"]'::jsonb",
    ];

    [Fact]
    public async Task incident_context_written_once_is_immutable_after_hash()
    {
        var org = Guid.CreateVersion7();
        await using var seed = await TenantScope.BeginAsync(Fixture.OwnerConnectionString, org);
        var row = await SeedAsync(seed, "public.incident", org);
        var id = ("id", row.Values["id"]);
        await seed.ExecuteAsync("""
            update public.incident
               set content_hash = @hash,
                   error_class = 'other',
                   redaction_report_hash = @hash,
                   context_missing = '[]'::jsonb,
                   suite_revision_id = (select r.suite_revision_id from public.run r where r.org_id = incident.org_id and r.id = incident.run_id),
                   environment_revision_id = (select r.environment_revision_id from public.run r where r.org_id = incident.org_id and r.id = incident.run_id)
             where id = @id
            """, id, ("hash", "sha256:" + new string('a', 64)));
        await seed.CommitAsync();

        await using var app = await TenantScope.BeginAsync(Fixture.AppConnectionString, org);
        foreach (var assignment in ContextAssignments)
        {
            await app.ExecuteAsync("savepoint before_context_update");
            var error = await app.CaptureErrorAsync($"update public.incident set {assignment} where id = @id", id);
            error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation, assignment);
            error.MessageText.ShouldContain("immutable once its hash is set", Case.Sensitive, assignment);
            await app.ExecuteAsync("rollback to savepoint before_context_update");
            await app.ExecuteAsync("release savepoint before_context_update");
        }

        await app.ExecuteAsync("savepoint before_linkage_update");
        var linkage = await app.CaptureErrorAsync(
            "update public.incident set attempt_id = gen_random_uuid() where id = @id", id);
        linkage.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        await app.ExecuteAsync("rollback to savepoint before_linkage_update");
    }

    [Fact]
    public async Task incident_context_keys_refuse_another_orgs_rows()
    {
        var org = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        await using var seed = await TenantScope.BeginAsync(Fixture.OwnerConnectionString, org);
        var incident = await SeedAsync(seed, "public.incident", org);
        await seed.SetAsync("evidgate.org_id", other.ToString("D", CultureInfo.InvariantCulture));
        var factory = await FactoryAsync(seed);
        var artifact = (await factory.CreateAsync("public.artifact", other, Token)).Values["id"];
        // The artifact's run already pins a suite and an environment revision of the other org.
        const string pinned = """
            select r.{0} from public.run r
              join public.artifact a on a.org_id = r.org_id and a.run_id = r.id
             where a.id = @artifact
            """;
        var suite = await seed.ScalarAsync<Guid>(string.Format(CultureInfo.InvariantCulture, pinned, "suite_revision_id"), ("artifact", artifact));
        var environment = await seed.ScalarAsync<Guid>(
            string.Format(CultureInfo.InvariantCulture, pinned, "environment_revision_id"), ("artifact", artifact));
        suite.ShouldNotBe(Guid.Empty);
        environment.ShouldNotBe(Guid.Empty);
        await seed.CommitAsync();

        await using var app = await TenantScope.BeginAsync(Fixture.AppConnectionString, org);
        foreach (var (column, constraint, foreign) in new (string, string, object)[]
        {
            ("trace_artifact_id", "incident_trace_artifact_fk", artifact),
            ("dom_artifact_id", "incident_dom_artifact_fk", artifact),
            ("a11y_artifact_id", "incident_a11y_artifact_fk", artifact),
            ("suite_revision_id", "incident_suite_revision_fk", suite),
            ("environment_revision_id", "incident_environment_revision_fk", environment),
        })
        {
            // Every other value is valid for the own org, so only the named key can refuse the row.
            var suiteValue = column == "suite_revision_id"
                ? "@foreign"
                : "(select r.suite_revision_id from public.run r where r.org_id = incident.org_id and r.id = incident.run_id)";
            var environmentValue = column == "environment_revision_id"
                ? "@foreign"
                : "(select r.environment_revision_id from public.run r where r.org_id = incident.org_id and r.id = incident.run_id)";
            var file = column.EndsWith("artifact_id", StringComparison.Ordinal) ? $", {column} = @foreign" : string.Empty;
            await app.ExecuteAsync("savepoint before_foreign_key");
            var error = await app.CaptureErrorAsync(
                $"""
                update public.incident
                   set content_hash = @hash, error_class = 'other', redaction_report_hash = @hash,
                       context_missing = '[]'::jsonb, suite_revision_id = {suiteValue},
                       environment_revision_id = {environmentValue}{file}
                 where id = @id
                """,
                ("id", incident.Values["id"]), ("hash", "sha256:" + new string('a', 64)), ("foreign", foreign));
            error.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation, column);
            error.ConstraintName.ShouldBe(constraint);
            await app.ExecuteAsync("rollback to savepoint before_foreign_key");
            await app.ExecuteAsync("release savepoint before_foreign_key");
        }
    }

    [Fact]
    public async Task incident_context_file_and_environment_keys_are_bound_to_the_project()
    {
        await using var owner = await TenantScope.BeginAsync(Fixture.OwnerConnectionString, Guid.CreateVersion7());
        var bound = await owner.ScalarAsync<long>(
            """
            select count(*) from pg_constraint
             where conrelid = 'public.incident'::regclass
               and conname in ('incident_environment_revision_fk', 'incident_dom_artifact_fk',
                               'incident_a11y_artifact_fk', 'incident_trace_artifact_fk')
               and pg_get_constraintdef(oid) like 'FOREIGN KEY (org_id, project_id, %'
            """);

        bound.ShouldBe(4);
    }

    [Fact]
    public async Task incident_insert_carrying_context_is_refused()
    {
        var org = Guid.CreateVersion7();
        await using var scope = await TenantScope.BeginAsync(Fixture.AppConnectionString, org);
        var attempt = (await SeedAsync(scope, "public.case_attempt", org)).Values["id"];
        const string insert = """
            insert into public.incident (id, org_id, project_id, run_id, attempt_id, case_id, case_revision_id,
                                         execution_key, engine, state, context_state, version, error_text)
            select @new_id, a.org_id, r.project_id, a.run_id, a.id, a.case_id, p.case_revision_id,
                   a.execution_key, 'playwright', 'open', 'pending', 1, 'carried'
              from public.case_attempt a
              join public.run r on r.org_id = a.org_id and r.id = a.run_id
              join public.planned_execution p on p.org_id = a.org_id and p.run_id = a.run_id
               and p.execution_key = a.execution_key
             where a.id = @attempt
            """;
        await scope.ExecuteAsync("savepoint before_context_insert");
        var error = await scope.CaptureErrorAsync(insert, ("new_id", Guid.CreateVersion7()), ("attempt", attempt));
        error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        error.MessageText.ShouldContain("written by the capture update");
        await scope.ExecuteAsync("rollback to savepoint before_context_insert");
        await scope.ExecuteAsync("release savepoint before_context_insert");
    }
}
