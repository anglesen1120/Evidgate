using System.Text.RegularExpressions;
using Isolation.Tests.Api;
using Npgsql;
using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>
/// The markers of rows a caller must never learn of: their ids, and the unique strings seeded only there.
/// An id or value the two sides mirror is no marker.
/// </summary>
public sealed partial class Victim
{
    private readonly HashSet<Guid> _ids;

    internal Victim(HashSet<Guid> ids, IReadOnlyList<string> strings)
    {
        ids.Remove(Guid.Empty);
        _ids = ids;
        Strings = strings;
    }

    /// <summary>The ids that belong to the other side only.</summary>
    public IReadOnlySet<Guid> Ids => _ids;

    /// <summary>The strings seeded on the other side only.</summary>
    public IReadOnlyList<string> Strings { get; }

    /// <summary>
    /// Fails when <paramref name="text"/> holds a marker. <paramref name="alreadyKnown"/> are ids the caller itself
    /// sent, for an answer that echoes them.
    /// </summary>
    public void AssertNoForeign(string text, string context, params Guid[] alreadyKnown)
    {
        ArgumentNullException.ThrowIfNull(text);

        var leaked = UuidsIn(text)
            .Where(id => _ids.Contains(id) && !alreadyKnown.Contains(id))
            .Select(id => id.ToString())
            .Concat(Strings.Where(marker => text.Contains(marker, StringComparison.OrdinalIgnoreCase)))
            .Distinct()
            .ToArray();
        leaked.ShouldBeEmpty($"{context}: the answer names rows the caller must not learn of\n{text}");
    }

    /// <summary>Checks the headers and the body of an answer, and returns the body.</summary>
    public async Task<string> AssertNoForeignAsync(HttpResponseMessage response, string context, params Guid[] alreadyKnown)
    {
        ArgumentNullException.ThrowIfNull(response);

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        var headers = response.Headers.Concat(response.Content.Headers)
            .Select(header => $"{header.Key}: {string.Join(',', header.Value)}");
        AssertNoForeign(string.Join('\n', headers) + "\n" + body, context, alreadyKnown);
        return body;
    }

    internal void Require(params Guid[] ids)
    {
        var missing = ids.Where(id => !_ids.Contains(id)).ToArray();
        if (missing.Length != 0)
        {
            throw new InvalidOperationException($"the oracle lost ids it must hold: {string.Join(", ", missing)}");
        }
    }

    /// <summary>Every uuid in the org's <c>organization</c> row and tenant rows.</summary>
    internal static async Task<HashSet<Guid>> UuidsOfOrgAsync(NpgsqlConnection db, Guid org, CancellationToken cancellationToken)
    {
        var found = new HashSet<Guid>();
        await CollectAsync(db, found, "select row_to_json(t)::text from public.organization t where t.id = @org", org, null, cancellationToken)
            .ConfigureAwait(false);
        foreach (var table in await OrgSnapshot.TenantTablesAsync(db, cancellationToken).ConfigureAwait(false))
        {
            await CollectAsync(db, found, $"select row_to_json(t)::text from {table.Sql} t where t.org_id = @org", org, null, cancellationToken)
                .ConfigureAwait(false);
        }

        return found;
    }

    /// <summary>Every uuid in the project's own row and in the tenant rows carrying its <c>project_id</c>.</summary>
    internal static async Task<HashSet<Guid>> UuidsOfProjectAsync(
        NpgsqlConnection db, Guid org, Guid project, CancellationToken cancellationToken)
    {
        var found = new HashSet<Guid>();
        await CollectAsync(
            db, found, "select row_to_json(t)::text from public.project t where t.org_id = @org and t.id = @project", org, project, cancellationToken)
            .ConfigureAwait(false);
        var tables = await OrgSnapshot.TenantTablesAsync(db, cancellationToken).ConfigureAwait(false);
        foreach (var table in tables.Where(table => table.HasProjectId))
        {
            await CollectAsync(
                db, found, $"select row_to_json(t)::text from {table.Sql} t where t.org_id = @org and t.project_id = @project", org, project, cancellationToken)
                .ConfigureAwait(false);
        }

        return found;
    }

    /// <summary>Every uuid of the rows that belong to the org as a whole and so to each of its projects.</summary>
    internal static async Task<HashSet<Guid>> UuidsOfOrgLevelAsync(NpgsqlConnection db, Guid org, CancellationToken cancellationToken)
    {
        var found = new HashSet<Guid>();
        await CollectAsync(db, found, "select row_to_json(t)::text from public.organization t where t.id = @org", org, null, cancellationToken)
            .ConfigureAwait(false);
        foreach (var table in (string[])["membership", "membership_role", "agent_pool", "service_identity"])
        {
            await CollectAsync(db, found, $"select row_to_json(t)::text from public.{table} t where t.org_id = @org", org, null, cancellationToken)
                .ConfigureAwait(false);
        }

        return found;
    }

    /// <summary>The ids of platform rows (built-in roles, catalogues), which both orgs share.</summary>
    internal static async Task<HashSet<Guid>> PlatformIdsAsync(NpgsqlConnection db, CancellationToken cancellationToken)
    {
        var shared = new List<string>();
        await using (var command = new NpgsqlCommand(
            """
            select c.table_name::text
              from information_schema.columns c
              join information_schema.tables t
                on t.table_schema = c.table_schema and t.table_name = c.table_name and t.table_type = 'BASE TABLE'
             where c.table_schema = 'public'
               and c.column_name = 'id'
               and c.table_name not in ('organization', 'user', 'platform_operator')
               and not exists (select 1 from information_schema.columns o
                                where o.table_schema = 'public' and o.table_name = c.table_name and o.column_name = 'org_id')
            """,
            db))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                shared.Add($"select t.id::text from {OrgSnapshot.Quoted(reader.GetString(0))} t");
            }
        }

        var tenant = await OrgSnapshot.TenantTablesAsync(db, cancellationToken).ConfigureAwait(false);
        shared.AddRange(tenant.Where(table => table.HasId).Select(table => $"select t.id::text from {table.Sql} t where t.org_id is null"));

        var found = new HashSet<Guid>();
        foreach (var sql in shared)
        {
            await CollectAsync(db, found, sql, null, null, cancellationToken).ConfigureAwait(false);
        }

        return found;
    }

    private static async Task CollectAsync(
        NpgsqlConnection db, HashSet<Guid> into, string sql, Guid? org, Guid? project, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, db);
        if (org is { } orgId)
        {
            command.Parameters.AddWithValue("org", orgId);
        }

        if (project is { } projectId)
        {
            command.Parameters.AddWithValue("project", projectId);
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            into.UnionWith(UuidsIn(reader.GetString(0)));
        }
    }

    internal static IEnumerable<Guid> UuidsIn(string text) => Uuid().Matches(text).Select(match => Guid.Parse(match.ValueSpan));

    [GeneratedRegex(
        "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|(?<![0-9a-fA-F])[0-9a-fA-F]{32}(?![0-9a-fA-F])",
        RegexOptions.None,
        matchTimeoutMilliseconds: 5000)]
    private static partial Regex Uuid();
}
