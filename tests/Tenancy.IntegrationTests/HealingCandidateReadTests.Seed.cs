using System.Globalization;

namespace Tenancy.IntegrationTests;

public sealed partial class HealingCandidateReadTests
{
    private const string ContextHash = "sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";

    private sealed record Seeded(Guid Incident, Guid Revision, Guid Artifact, List<Guid> Candidates);

    /// <summary>The parents of a candidate and one <c>proposed</c> candidate per instant, in the given order.</summary>
    private async Task<Seeded> SeedAsync(World world, params DateTimeOffset[] createdAt)
    {
        var parents = await SeedParentsAsync(world);
        var candidates = new List<Guid>(createdAt.Length);
        foreach (var instant in createdAt)
        {
            candidates.Add(await SeedCandidateAsync(world, parents, instant));
        }

        return parents with { Candidates = candidates };
    }

    /// <summary>A failed attempt's incident, an approved script revision and a run-less patch file.</summary>
    private async Task<Seeded> SeedParentsAsync(World world)
    {
        var (org, project) = (world.Org, world.Project);
        var plan = await EvaluationPlanSeeder.SeedAsync(fixture, world.Database, org, 1);
        var incident = Guid.CreateVersion7();
        var author = Guid.CreateVersion7();
        var node = Guid.CreateVersion7();
        var item = Guid.CreateVersion7();
        var manual = Guid.CreateVersion7();
        var script = Guid.CreateVersion7();
        var revision = Guid.CreateVersion7();
        var artifact = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            world.Database,
            $$"""
            insert into public.case_attempt (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status)
            select gen_random_uuid(), p.org_id, p.run_id, p.execution_key, rev.case_id, 1, 'failed', 'failed'
              from public.planned_execution p join public.test_revision rev on (rev.org_id, rev.id) = (p.org_id, p.case_revision_id)
             where p.org_id = '{{org:D}}' and p.run_id = '{{plan.RunId:D}}';
            insert into public.incident (id, org_id, project_id, run_id, attempt_id, case_id, case_revision_id, execution_key, engine)
            select '{{incident:D}}', a.org_id, '{{project:D}}', a.run_id, a.id, a.case_id, p.case_revision_id, a.execution_key, 'playwright'
              from public.case_attempt a join public.planned_execution p using (org_id, run_id, execution_key)
             where a.org_id = '{{org:D}}' and a.run_id = '{{plan.RunId:D}}';
            insert into public.membership (id, org_id, invited_email)
            values ('{{author:D}}', '{{org:D}}', 'author-{{author:N}}@example.test');
            insert into public.feature_node (id, org_id, project_id, parent_id, kind, title, position)
            values ('{{node:D}}', '{{org:D}}', '{{project:D}}', null, 'module', 'Node', 0);
            insert into public.checklist_item (id, org_id, project_id, feature_node_id, title, priority, state, source, position)
            values ('{{item:D}}', '{{org:D}}', '{{project:D}}', '{{node:D}}', 'Item', 'high', 'active', 'manual', 0);
            insert into public.manual_test_case (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source)
            values ('{{manual:D}}', '{{org:D}}', '{{project:D}}', '{{item:D}}', 'SC-0001', 'Case', '{}'::jsonb, 'high', 'approved', 'manual');
            insert into public.generated_script
              (id, org_id, project_id, manual_test_case_id, manual_case_version_no, environment_name, environment_url_hash,
               state, content, content_hash, lint_state, bound_count, unbound_count, not_applicable_count, created_by)
            select '{{script:D}}', '{{org:D}}', '{{project:D}}', '{{manual:D}}', 1, 'staging', '{{ContextHash}}', 'draft', c.content,
                   'sha256:' || encode(sha256(convert_to(c.content, 'UTF8')), 'hex'), 'unavailable', 1, 0, 0, '{{author:D}}'
              from (select '// isolated script'::text as content) c;
            insert into public.script_revision
              (id, org_id, project_id, script_id, manual_test_case_id, manual_case_version_no, content, content_hash,
               lint_state, approved_by)
            select '{{revision:D}}', org_id, project_id, id, manual_test_case_id, manual_case_version_no, content, content_hash,
                   lint_state, created_by
              from public.generated_script where id = '{{script:D}}';
            insert into public.artifact
              (id, org_id, project_id, kind, object_key, media_type, checksum, sensitivity, scan_state, state, bytes)
            values ('{{artifact:D}}', '{{org:D}}', '{{project:D}}', 'patch', 'org/{{org:D}}/project/{{project:D}}/input/{{artifact:D}}',
                    'application/json', '{{ContextHash}}', 'normal', 'clean', 'ready', 256);
            """);

        return new Seeded(incident, revision, artifact, []);
    }

    private async Task<Guid> SeedCandidateAsync(World world, Seeded parents, DateTimeOffset createdAt)
    {
        var id = Guid.CreateVersion7();
        var created = createdAt.ToString("O", CultureInfo.InvariantCulture);
        var expires = createdAt.AddHours(72).ToString("O", CultureInfo.InvariantCulture);
        await fixture.ExecuteAsync(
            world.Database,
            $$"""
            insert into public.healing_candidate
              (id, org_id, project_id, incident_id, strategy, candidate_hash, base_script_revision, base_content_hash,
               context_hash, rule_version, step_no, old_locator, new_locator, patch_artifact_id, uniqueness, confidence,
               retrieval_refs, expires_at, created_at)
            select '{{id:D}}', org_id, project_id, '{{parents.Incident:D}}', 'role',
                   'sha256:' || md5('{{id:D}}') || md5('x{{id:D}}'), id, content_hash, '{{ContextHash}}', 'locator-rules-v1', 3,
                   '{"strategy":"role","exact":true,"role":"button","name":"Save"}',
                   '{"strategy":"role","exact":true,"role":"button","name":"Save changes"}',
                   '{{parents.Artifact:D}}', 'proven', 0.900, jsonb_build_array('{{parents.Incident:D}}'), '{{expires}}', '{{created}}'
              from public.script_revision where id = '{{parents.Revision:D}}'
            """);
        return id;
    }
}
