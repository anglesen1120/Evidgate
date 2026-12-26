using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The stored rows a result text is read from that <see cref="ReleaseReportSeed"/> does not write: the project's
/// languages and the error text of a failed test.
/// </summary>
internal static class ResultRunSeed
{
    /// <summary>AI settings with Vietnamese and English enabled, written by the world's admin.</summary>
    internal static Task LanguagesAsync(ManualRunWorld world) => world.ExecuteAsync($"""
        insert into public.project_ai_settings
            (id, org_id, project_id, version_no, languages, priority_criterion_critical, priority_criterion_high,
             content_hash, author_membership_id)
        select '{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', 1, array['vi', 'en'],
               'blocks payment', 'blocks a main flow', 'sha256:' || repeat('d', 64), m.id
          from public.membership m
         where m.org_id = '{world.Org:D}' and m.user_id = '{world.Admin:D}';
        """);

    /// <summary>The finished-test event that carries one case's error text; a later revision freezes it.</summary>
    internal static async Task ErrorAsync(ManualRunWorld world, SeededRun run, int index, string errorText)
    {
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Create(CultureInfo.InvariantCulture, $"{run.Tag}|exec|{index}"))));
        var payload = JsonSerializer.Serialize(new { ext = new { error_summary = errorText } })
            .Replace("'", "''", StringComparison.Ordinal);
        await world.ExecuteAsync($$"""
            insert into public.producer_slot (id, org_id, run_id, shard_index, producer_id)
            select '{{Guid.CreateVersion7():D}}', '{{world.Org:D}}', '{{run.RunId:D}}', 1, 'shard-1'
             where not exists (select 1 from public.producer_slot
                                where org_id = '{{world.Org:D}}' and run_id = '{{run.RunId:D}}' and producer_id = 'shard-1');
            insert into public.event
                (id, org_id, run_id, event_id, producer_id, sequence, execution_key, attempt_no, type, payload_hash, payload)
            values ('{{Guid.CreateVersion7():D}}', '{{world.Org:D}}', '{{run.RunId:D}}', '{{Guid.CreateVersion7():D}}', 'shard-1',
                    {{index.ToString(CultureInfo.InvariantCulture)}}, '{{key}}', 1, 'test.finished', 'sha256:' || repeat('b', 64),
                    '{{payload}}'::jsonb);
            """);
    }
}
