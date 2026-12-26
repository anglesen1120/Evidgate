using Npgsql;
using NpgsqlTypes;

namespace Hosts.IntegrationTests.SecretCanary;

/// <summary>One place a canary was found: where, and which canary (never the value).</summary>
internal sealed record CanaryHit(string Surface, string Location, string Canary)
{
    public override string ToString() => $"{Surface}: {Location} holds {Canary}";
}

/// <summary>What the catalog scan looked at, so a test can refuse a scan that saw almost nothing.</summary>
internal sealed record ScanCoverage(int Columns, int Tables, IReadOnlyList<string> Skipped);

/// <summary>
/// The database half of the scan. The columns come from the catalog (pg_attribute) as the superuser, so a
/// column added tomorrow is searched without anyone editing a list: every base or partitioned table outside
/// the system schemas, every column whose type is text-like, json, jsonb, bytea, an enum, a domain over one of
/// them, or an array of those. Text is matched case-insensitively on its cast; bytea on the raw bytes.
/// </summary>
internal static class CanaryScan
{
    private const string ColumnQuery = """
        select n.nspname, c.relname, a.attname,
               case when bt.typname in ('bytea', '_bytea') then 'bytea' else 'text' end as kind,
               (bt.typcategory = 'A') as is_array
          from pg_attribute a
          join pg_class c on c.oid = a.attrelid and c.relkind in ('r', 'p')
          join pg_namespace n on n.oid = c.relnamespace
          join pg_type t on t.oid = a.atttypid
          join pg_type bt on bt.oid = case when t.typtype = 'd' then t.typbasetype else t.oid end
          left join pg_type et on et.oid = bt.typelem and bt.typcategory = 'A'
         where a.attnum > 0
           and not a.attisdropped
           and n.nspname not in ('pg_catalog', 'information_schema')
           and n.nspname not like 'pg\_toast%'
           and n.nspname not like 'pg\_temp%'
           and (
                 coalesce(et.typname, bt.typname) in ('text', 'varchar', 'bpchar', 'name', 'citext', 'json', 'jsonb', 'bytea')
              or coalesce(et.typtype, bt.typtype) = 'e')
         order by n.nspname, c.relname, a.attnum
        """;

    /// <summary>Searches every discovered column for any canary form and returns the hits and the coverage.</summary>
    internal static async Task<(IReadOnlyList<CanaryHit> Hits, ScanCoverage Coverage)> ScanAsync(
        string superuserConnectionString, IReadOnlyCollection<Canary> canaries, CancellationToken cancellationToken)
    {
        var textForms = canaries
            .SelectMany(canary => canary.TextForms.Select(form => (Form: form.ToLowerInvariant(), Canary: canary.ToString())))
            .DistinctBy(item => item.Form)
            .ToArray();
        var byteForms = canaries
            .SelectMany(canary => canary.ByteForms.Select(form => (Form: form, Canary: canary.ToString())))
            .ToArray();

        await using var connection = new NpgsqlConnection(superuserConnectionString);
        await connection.OpenAsync(cancellationToken);

        var columns = await ReadColumnsAsync(connection, cancellationToken);
        var hits = new List<CanaryHit>();
        foreach (var column in columns)
        {
            var found = column.Kind == "bytea"
                ? await FindBytesAsync(connection, column, byteForms, cancellationToken)
                : await FindTextAsync(connection, column, textForms, cancellationToken);
            hits.AddRange(found.Select(name => new CanaryHit("database", column.ToString(), name)));
        }

        var tables = columns.Select(column => (column.Schema, column.Table)).Distinct().Count();

        return (hits, new ScanCoverage(columns.Count, tables, []));
    }

    /// <summary>Finds canary forms in a list of captured text lines (logs, span or metric tags, response bodies).</summary>
    internal static IEnumerable<string> FindInTexts(IEnumerable<string> texts, IReadOnlyCollection<Canary> canaries)
    {
        var forms = canaries
            .SelectMany(canary => canary.TextForms.Select(form => (Form: form, Canary: canary.ToString())))
            .ToArray();

        foreach (var text in texts)
        {
            foreach (var (form, canary) in forms)
            {
                if (text.Contains(form, StringComparison.OrdinalIgnoreCase))
                {
                    yield return canary;
                }
            }
        }
    }

    private static async Task<List<ColumnRef>> ReadColumnsAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        var columns = new List<ColumnRef>();
        await using var command = new NpgsqlCommand(ColumnQuery, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            columns.Add(new ColumnRef(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetBoolean(4)));
        }

        return columns;
    }

    private static async Task<IReadOnlyList<string>> FindTextAsync(
        NpgsqlConnection connection,
        ColumnRef column,
        (string Form, string Canary)[] forms,
        CancellationToken cancellationToken)
    {
        // The cast is a text of the whole value (an array literal, a jsonb document), so one position() covers
        // every element; lower() on both sides makes the search case-insensitive.
        var sql = $"select distinct m.canary from {column.Relation} t, unnest(@forms, @names) as m(form, canary) "
            + $"where position(m.form in lower(t.{column.Quoted}::text)) > 0";

        return await ReadNamesAsync(
            connection,
            sql,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("forms", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = forms.Select(item => item.Form).ToArray() });
                command.Parameters.Add(new NpgsqlParameter("names", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = forms.Select(item => item.Canary).ToArray() });
            },
            cancellationToken);
    }

    private static async Task<IReadOnlyList<string>> FindBytesAsync(
        NpgsqlConnection connection,
        ColumnRef column,
        (byte[] Form, string Canary)[] forms,
        CancellationToken cancellationToken)
    {
        var value = column.IsArray
            ? $"select e from unnest(t.{column.Quoted}) as e"
            : $"select t.{column.Quoted} as e";
        var sql = $"select distinct m.canary from {column.Relation} t, "
            + $"unnest(@names, @hex) as m(canary, hex) "
            + $"where exists (select 1 from ({value}) v where position(decode(m.hex, 'hex') in v.e) > 0)";

        return await ReadNamesAsync(
            connection,
            sql,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("names", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = forms.Select(item => item.Canary).ToArray() });
                command.Parameters.Add(new NpgsqlParameter("hex", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = forms.Select(item => Convert.ToHexStringLower(item.Form)).ToArray() });
            },
            cancellationToken);
    }

    private static async Task<IReadOnlyList<string>> ReadNamesAsync(
        NpgsqlConnection connection, string sql, Action<NpgsqlCommand> parameters, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        parameters(command);
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private sealed record ColumnRef(string Schema, string Table, string Column, string Kind, bool IsArray)
    {
        internal string Relation => Quote(Schema) + "." + Quote(Table);

        internal string Quoted => Quote(Column);

        public override string ToString() => $"{Schema}.{Table}.{Column}";

        private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
