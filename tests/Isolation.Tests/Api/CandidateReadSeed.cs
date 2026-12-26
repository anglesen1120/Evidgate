using Npgsql;

namespace Isolation.Tests.Api;

internal static class CandidateReadSeed
{
    // Two candidates so the one-row walk has a second page; both share one run-less patch file.
    internal static async Task<IReadOnlyList<Guid>> SeedAsync(
        string connectionString, Guid org, Guid project, Guid incident, Guid approvedScript, CancellationToken token)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(token);
        const string sql = """
            with patch as (
                insert into public.artifact
                    (id, org_id, project_id, kind, object_key, media_type, checksum, sensitivity, scan_state, state, bytes)
                select f.id, @org, @project, 'patch',
                       'org/' || @org::text || '/project/' || @project::text || '/input/' || f.id::text,
                       'application/json', 'sha256:' || repeat('e', 64), 'normal', 'clean', 'ready', 256
                  from (select gen_random_uuid() as id) f
                returning id
            )
            insert into public.healing_candidate
                (id, org_id, project_id, incident_id, strategy, candidate_hash, base_script_revision, base_content_hash,
                 context_hash, rule_version, step_no, old_locator, new_locator, patch_artifact_id, uniqueness, confidence,
                 expires_at)
            select gen_random_uuid(), @org, @project, @incident, 'role', 'sha256:' || repeat(n.hex, 64), r.id, r.content_hash,
                   'sha256:' || repeat('c', 64), 'locator-rules-v1', 1,
                   '{"strategy":"role","role":"button","name":"Save","exact":true}',
                   '{"strategy":"role","role":"button","name":"Save changes","exact":true}',
                   patch.id, 'proven', 0.900, now() + interval '72 hours'
              from public.script_revision r
             cross join patch
             cross join (values ('a'), ('b')) as n(hex)
             where r.org_id = @org and r.project_id = @project and r.script_id = @script
            returning id
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("org", org);
        command.Parameters.AddWithValue("project", project);
        command.Parameters.AddWithValue("incident", incident);
        command.Parameters.AddWithValue("script", approvedScript);
        var ids = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids.Count == 2 ? ids : throw new InvalidOperationException("the approved script has no revision to base a candidate on");
    }
}
