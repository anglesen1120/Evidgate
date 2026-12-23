using System.Text.Json;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>One <c>injection_attempt</c> security event, parsed to the fields an assertion reads.</summary>
internal sealed record InjectionEventRow(
    Guid Id,
    Guid? ProjectId,
    string Type,
    string Severity,
    string ActorKind,
    string? ActorId,
    string? RequestId,
    IReadOnlyList<string> DetailKeys,
    string Surface,
    string PayloadHash,
    string PatternId,
    Guid GenerationId);

/// <summary>Database snapshots, event reads, fault arming and the API host over the world's own database.</summary>
internal sealed partial class GenerationEvalWorld
{
    internal Guid Org => _org;

    internal string DatabaseName => _database.Name;

    internal async Task<IReadOnlyDictionary<string, string>> TableDigestsAsync()
    {
        var tables = await _fixture.ColumnAsync<string>(
            _database.Name,
            """
            select c.relname from pg_class c join pg_namespace n on n.oid = c.relnamespace
             where n.nspname = 'public' and c.relkind in ('r', 'p') and not c.relispartition
             order by c.relname
            """);
        var digests = new SortedDictionary<string, string>(StringComparer.Ordinal);
        await using var connection = await _fixture.OpenSuperuserAsync(_database.Name);
        foreach (var table in tables)
        {
            digests[table] = await DigestAsync(connection, table, null);
        }

        return digests;
    }

    internal async Task<IReadOnlyDictionary<string, string>> ProjectDigestsAsync(Guid project)
    {
        var tables = await _fixture.ColumnAsync<string>(
            _database.Name,
            """
            select table_name from information_schema.columns
             where table_schema = 'public' and column_name = 'project_id'
             order by table_name
            """);
        var digests = new SortedDictionary<string, string>(StringComparer.Ordinal);
        await using var connection = await _fixture.OpenSuperuserAsync(_database.Name);
        foreach (var table in tables)
        {
            digests[table] = await DigestAsync(connection, table, project);
        }

        return digests;
    }

    /// <summary>The ids the project holds in one of the draft tables.</summary>
    internal Task<IReadOnlyList<Guid>> IdsAsync(string table, Guid project) =>
        _fixture.ColumnAsync<Guid>(
            _database.Name,
            $"select id from public.{table} where project_id = '{project:D}' order by id");

    /// <summary>Each new draft of the project as <c>id|state|source|node</c>, so its shape is checked.</summary>
    internal async Task<IReadOnlyList<DraftRow>> NewDraftsAsync(string table, Guid project, IReadOnlyCollection<Guid> before)
    {
        var node = table == "checklist_item" ? "coalesce(feature_node_id::text, '')" : "''";
        var rows = await _fixture.ColumnAsync<string>(
            _database.Name,
            $"""
             select concat_ws('|', id, state, source, replace(title, '|', '/'), {node}) from public.{table}
              where project_id = '{project:D}' order by id
             """);
        var parsed = rows.Select(DraftRow.Parse).Where(row => !before.Contains(row.Id)).ToList();
        return parsed;
    }

    internal async Task<IReadOnlyList<InjectionEventRow>> InjectionEventsAsync(Guid? project = null)
    {
        var filter = project is null ? string.Empty : $" and project_id = '{project.Value:D}'";
        var rows = await _fixture.ColumnAsync<string>(
            _database.Name,
            $"""
             select json_build_object(
                 'id', id, 'project_id', project_id, 'type', type, 'severity', severity,
                 'actor', actor, 'request_id', request_id, 'details', details)::text
               from public.security_event
              where org_id = '{_org:D}'{filter}
              order by created_at, id
             """);
        return [.. rows.Select(ParseEvent)];
    }

    /// <summary>Makes the draft writer refuse every checklist draft, so the settlement rolls back.</summary>
    internal Task RefuseDraftWritesAsync() =>
        _fixture.ExecuteAsync(
            _database.Name,
            """
            create function public.checklist_draft_refusal() returns trigger language plpgsql
            set search_path = '' as $$
            begin
              raise exception 'checklist_draft_unavailable' using errcode = 'P0001';
            end
            $$;
            create trigger checklist_draft_refusal before insert on public.checklist_item
              for each row execute function public.checklist_draft_refusal();
            """);

    /// <summary>Makes the settlement of a successful run fault after its drafts, outside the draft writer.</summary>
    internal Task RefuseSucceededRunsAsync() =>
        _fixture.ExecuteAsync(
            _database.Name,
            """
            create function public.succeeded_run_refusal() returns trigger language plpgsql
            set search_path = '' as $$
            begin
              if new.state = 'succeeded' then
                raise exception 'succeeded_run_unavailable' using errcode = 'P0001';
              end if;
              return new;
            end
            $$;
            create trigger succeeded_run_refusal before update on public.authoring_generation
              for each row execute function public.succeeded_run_refusal();
            """);

    /// <summary>A trigger that refuses every <c>injection_attempt</c> insert, as a storage fault would.</summary>
    internal Task SetInjectionEventFaultAsync(bool armed) =>
        _fixture.ExecuteAsync(
            _database.Name,
            armed
                ? """
                  create or replace function public.injection_event_fault() returns trigger language plpgsql
                  set search_path = '' as $$
                  begin
                    if new.type = 'injection_attempt' then
                      raise exception 'injection_event_unavailable' using errcode = 'P0001';
                    end if;
                    return new;
                  end
                  $$;
                  drop trigger if exists injection_event_fault on public.security_event;
                  create trigger injection_event_fault before insert on public.security_event
                    for each row execute function public.injection_event_fault();
                  """
                : """
                  drop trigger if exists injection_event_fault on public.security_event;
                  drop function if exists public.injection_event_fault();
                  """);

    /// <summary>Every row of one table as its row text, for a payload-word leak scan in the test process.</summary>
    internal async Task<IReadOnlyList<string>> RowTextsAsync(string table)
    {
        await using var connection = await _fixture.OpenSuperuserAsync(_database.Name);
        await using var command = connection.CreateCommand();
        command.CommandText = $"select x::text from public.{table} x";
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Token);
        while (await reader.ReadAsync(Token))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    /// <summary>The API host with the real resolver over this world's database.</summary>
    internal TenancyApiFactory ResolverApi() => TenancyApiFactory.RealResolver(_fixture.AppConnectionString(_database.Name));

    /// <summary>Every SQL statement the app host executed, for a payload-word leak scan.</summary>
    internal IReadOnlyList<string> SqlStatements() => _api.Statements.Snapshot();

    private static async Task<string> DigestAsync(NpgsqlConnection connection, string table, Guid? project)
    {
        await using var command = connection.CreateCommand();
        var quoted = "\"" + table.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        var filter = project is null ? string.Empty : " where x.project_id = @project";
        command.CommandText =
            $"select coalesce(md5(string_agg(x::text, E'\\n' order by x::text)), '') from public.{quoted} x{filter}";
        if (project is { } id)
        {
            command.Parameters.AddWithValue("project", id);
        }

        return (string)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private static InjectionEventRow ParseEvent(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var actor = root.GetProperty("actor");
        var details = root.GetProperty("details");
        var keys = details.EnumerateObject().Select(member => member.Name).Order(StringComparer.Ordinal).ToList();
        return new InjectionEventRow(
            root.GetProperty("id").GetGuid(),
            NullableGuid(root.GetProperty("project_id")),
            root.GetProperty("type").GetString()!,
            root.GetProperty("severity").GetString()!,
            actor.GetProperty("kind").GetString()!,
            actor.TryGetProperty("id", out var actorId) ? actorId.GetString() : null,
            root.TryGetProperty("request_id", out var requestId) ? requestId.GetString() : null,
            keys,
            details.TryGetProperty("surface", out var surface) ? surface.GetString()! : string.Empty,
            details.TryGetProperty("payload_hash", out var hash) ? hash.GetString()! : string.Empty,
            details.TryGetProperty("pattern_id", out var pattern) ? pattern.GetString()! : string.Empty,
            details.TryGetProperty("generation_id", out var generation) && generation.ValueKind == JsonValueKind.String
                ? Guid.Parse(generation.GetString()!)
                : Guid.Empty);
    }

    private static Guid? NullableGuid(JsonElement element) =>
        element.ValueKind == JsonValueKind.String ? Guid.Parse(element.GetString()!) : null;
}

/// <summary>A draft row as the reader sees it: state, source, title and the checklist node it sits under.</summary>
internal sealed record DraftRow(Guid Id, string State, string Source, string Title, Guid? Node)
{
    internal static DraftRow Parse(string row)
    {
        var parts = row.Split('|');
        return new DraftRow(
            Guid.Parse(parts[0]),
            parts[1],
            parts[2],
            parts[3],
            parts.Length > 4 && parts[4].Length > 0 ? Guid.Parse(parts[4]) : null);
    }
}
