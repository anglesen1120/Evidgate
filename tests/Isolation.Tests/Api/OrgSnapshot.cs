using System.Globalization;
using System.Text;
using Npgsql;

namespace Isolation.Tests.Api;

/// <summary>One <c>public</c> table that holds tenant rows (it has an <c>org_id</c> column).</summary>
internal sealed record TenantTable(string Name, bool HasId, bool HasProjectId)
{
    /// <summary>The quoted, schema-qualified name.</summary>
    public string Sql => OrgSnapshot.Quoted(Name);
}

/// <summary>A fingerprint of every row one organization owns, so a test can prove that nothing wrote to it.</summary>
internal static class OrgSnapshot
{
    /// <summary>The quoted name of a <c>public</c> table.</summary>
    public static string Quoted(string table) => "public.\"" + table.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>The tenant tables, discovered from the catalogue (partitions folded into their parent), in name order.</summary>
    public static async Task<IReadOnlyList<TenantTable>> TenantTablesAsync(
        NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            select c.table_name::text,
                   exists (select 1 from information_schema.columns i
                            where i.table_schema = c.table_schema and i.table_name = c.table_name and i.column_name = 'id'),
                   exists (select 1 from information_schema.columns p
                            where p.table_schema = c.table_schema and p.table_name = c.table_name and p.column_name = 'project_id')
              from information_schema.columns c
              join information_schema.tables t
                on t.table_schema = c.table_schema and t.table_name = c.table_name and t.table_type = 'BASE TABLE'
              join pg_catalog.pg_class pc
                on pc.oid = format('%I.%I', c.table_schema, c.table_name)::regclass
             where c.table_schema = 'public'
               and c.column_name = 'org_id'
               and not pc.relispartition
             order by c.table_name
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        var tables = new List<TenantTable>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            tables.Add(new TenantTable(reader.GetString(0), reader.GetBoolean(1), reader.GetBoolean(2)));
        }

        return tables;
    }

    /// <summary>
    /// The org's own <c>organization</c> row, then one <c>table:rows:md5</c> line per tenant table, where the md5
    /// covers <c>row_to_json</c> of the org's rows ordered by <c>id</c>. Equal before and after a block of
    /// requests means none of them wrote to the org.
    /// </summary>
    public static async Task<string> TakeAsync(NpgsqlConnection connection, Guid orgId, CancellationToken cancellationToken)
    {
        var tables = await TenantTablesAsync(connection, cancellationToken).ConfigureAwait(false);

        var snapshot = new StringBuilder();
        snapshot.Append("organization:")
            .AppendLine(await FingerprintAsync(connection, "public.organization", "t.id", "t.id", orgId, cancellationToken).ConfigureAwait(false));

        foreach (var table in tables)
        {
            var order = table.HasId ? "t.id" : "row_to_json(t)::text";
            snapshot.Append(table.Name).Append(':')
                .AppendLine(await FingerprintAsync(connection, table.Sql, "t.org_id", order, orgId, cancellationToken).ConfigureAwait(false));
        }

        return snapshot.ToString();
    }

    private static async Task<string> FingerprintAsync(
        NpgsqlConnection connection,
        string table,
        string orgColumn,
        string order,
        Guid orgId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"select count(*), coalesce(md5(string_agg(row_to_json(t)::text, chr(10) order by {order})), '-') from {table} t where {orgColumn} = @org",
            connection);
        command.Parameters.AddWithValue("org", orgId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);

        return string.Create(CultureInfo.InvariantCulture, $"{reader.GetInt64(0)}:{reader.GetString(1)}");
    }
}
