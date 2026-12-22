using System.Globalization;
using System.Text;
using Npgsql;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The SQL reads and raw statements of <see cref="AiSpendTestWorld"/>, run as the superuser on its dedicated database.</summary>
internal sealed partial class AiSpendTestWorld
{
    internal Task<T> ScalarAsync<T>(string sql) => Fixture.ScalarAsync<T>(Database.Name, sql);

    internal Task ExecuteAsync(string sql) => Fixture.ExecuteAsync(Database.Name, sql);

    internal async Task<DateOnly> TodayAsync()
    {
        var text = await ScalarAsync<string>("select (now() at time zone 'utc')::date::text");
        return DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    internal Task<long> SpendMicroAsync(DateOnly day) =>
        ScalarAsync<long>(
            $"select coalesce((select spent_micro from public.ai_spend_global where day = '{day:yyyy-MM-dd}'), 0)");

    internal Task<bool> AlertedAsync(DateOnly day) =>
        ScalarAsync<bool>(
            $"select coalesce((select alerted_at is not null from public.ai_spend_global where day = '{day:yyyy-MM-dd}'), false)");

    internal Task<long> OpenReserveCountAsync() =>
        ScalarAsync<long>("select count(*) from public.ai_credit_open_reserve");

    internal async Task<(long Balance, long Reserved)> AccountAsync(Guid org)
    {
        var text = await ScalarAsync<string>(
            $"select balance_micro || '|' || reserved_micro from public.ai_credit_account where org_id = '{org:D}'");
        var parts = text.Split('|');
        return (long.Parse(parts[0], CultureInfo.InvariantCulture), long.Parse(parts[1], CultureInfo.InvariantCulture));
    }

    internal async Task<(long? Cap, DateOnly? Start, long Spent)> AccountPeriodAsync(Guid org)
    {
        var text = await ScalarAsync<string>(
            $"""
            select coalesce(period_cap_micro::text, '') || '|' || coalesce(period_start::text, '') || '|'
                   || period_spent_micro::text
              from public.ai_credit_account where org_id = '{org:D}'
            """);
        var parts = text.Split('|');
        return (
            parts[0].Length == 0 ? null : long.Parse(parts[0], CultureInfo.InvariantCulture),
            parts[1].Length == 0 ? null : DateOnly.ParseExact(parts[1], "yyyy-MM-dd", CultureInfo.InvariantCulture),
            long.Parse(parts[2], CultureInfo.InvariantCulture));
    }

    internal async Task<(decimal UsedCost, int UsedTokens)> BudgetUsageAsync(Guid project)
    {
        var text = await ScalarAsync<string>(
            $"select used_cost::text || '|' || used_tokens::text from public.healing_llm_budget where project_id = '{project:D}'");
        var parts = text.Split('|');
        return (
            decimal.Parse(parts[0], CultureInfo.InvariantCulture),
            int.Parse(parts[1], CultureInfo.InvariantCulture));
    }

    internal async Task<IReadOnlyList<SpendCallRow>> CallsAsync(Guid org)
    {
        await using var connection = await Fixture.OpenSuperuserAsync(Database.Name);
        await using var command = new NpgsqlCommand(
            """
            select id, status, attempt, tokens, cost, cost_micro, unavailable_reason, optin_id, request_hash
              from public.healing_llm_call
             where org_id = @org
             order by created_at, id
            """,
            connection);
        command.Parameters.AddWithValue("org", org);
        var token = TestContext.Current.CancellationToken;
        var rows = new List<SpendCallRow>();
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            rows.Add(new SpendCallRow(
                await reader.GetFieldValueAsync<Guid>(0, token),
                await reader.GetFieldValueAsync<string>(1, token),
                await reader.GetFieldValueAsync<int>(2, token),
                await reader.GetFieldValueAsync<int>(3, token),
                await reader.GetFieldValueAsync<decimal>(4, token),
                await reader.IsDBNullAsync(5, token) ? null : await reader.GetFieldValueAsync<long>(5, token),
                await reader.IsDBNullAsync(6, token) ? null : await reader.GetFieldValueAsync<string>(6, token),
                await reader.IsDBNullAsync(7, token) ? null : await reader.GetFieldValueAsync<Guid>(7, token),
                await reader.IsDBNullAsync(8, token) ? null : await reader.GetFieldValueAsync<string>(8, token)));
        }

        return rows;
    }

    internal async Task<IReadOnlyList<SpendIntentRow>> IntentsAsync(Guid org)
    {
        await using var connection = await Fixture.OpenSuperuserAsync(Database.Name);
        await using var command = new NpgsqlCommand(
            """
            select id, optin_id, request_hash, resolved_at, call_id, credit_call_id, attempt, tokens, cost
              from public.ai_transfer_intent
             where org_id = @org
             order by created_at, id
            """,
            connection);
        command.Parameters.AddWithValue("org", org);
        var token = TestContext.Current.CancellationToken;
        var rows = new List<SpendIntentRow>();
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            rows.Add(new SpendIntentRow(
                await reader.GetFieldValueAsync<Guid>(0, token),
                await reader.GetFieldValueAsync<Guid>(1, token),
                await reader.GetFieldValueAsync<string>(2, token),
                await reader.IsDBNullAsync(3, token)
                    ? null
                    : await reader.GetFieldValueAsync<DateTimeOffset>(3, token),
                await reader.IsDBNullAsync(4, token) ? null : await reader.GetFieldValueAsync<Guid>(4, token),
                await reader.IsDBNullAsync(5, token) ? null : await reader.GetFieldValueAsync<Guid>(5, token),
                await reader.GetFieldValueAsync<int>(6, token),
                await reader.GetFieldValueAsync<int>(7, token),
                await reader.GetFieldValueAsync<decimal>(8, token)));
        }

        return rows;
    }

    internal async Task<IReadOnlyList<CreditEntryRow>> CreditEntriesAsync(Guid org)
    {
        await using var connection = await Fixture.OpenSuperuserAsync(Database.Name);
        await using var command = new NpgsqlCommand(
            "select kind from public.ai_credit_entry where org_id = @org order by created_at, id",
            connection);
        command.Parameters.AddWithValue("org", org);
        var token = TestContext.Current.CancellationToken;
        var rows = new List<CreditEntryRow>();
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            rows.Add(new CreditEntryRow(await reader.GetFieldValueAsync<string>(0, token)));
        }

        return rows;
    }

    internal async Task<IReadOnlyList<(string Kind, Guid? CallId)>> CreditEntryCallsAsync(Guid org)
    {
        await using var connection = await Fixture.OpenSuperuserAsync(Database.Name);
        await using var command = new NpgsqlCommand(
            "select kind, call_id from public.ai_credit_entry where org_id = @org order by created_at, id",
            connection);
        command.Parameters.AddWithValue("org", org);
        var token = TestContext.Current.CancellationToken;
        var rows = new List<(string, Guid?)>();
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            rows.Add((
                await reader.GetFieldValueAsync<string>(0, token),
                await reader.IsDBNullAsync(1, token) ? null : await reader.GetFieldValueAsync<Guid>(1, token)));
        }

        return rows;
    }

    internal async Task<IReadOnlyList<(Guid Org, Guid Project, Guid Call, long Amount)>> StaleReservesAsync(
        DateTimeOffset before,
        int limit)
    {
        await using var connection = await new AiSpendSweepRoleSource(Fixture, Database.Name).OpenAsync();
        await using var command = new NpgsqlCommand(
            "select org_id, project_id, call_id, amount_micro from evidgate.stale_ai_credit_reserves(@before, @limit)",
            connection);
        command.Parameters.AddWithValue("before", before);
        command.Parameters.AddWithValue("limit", limit);
        var token = TestContext.Current.CancellationToken;
        var rows = new List<(Guid, Guid, Guid, long)>();
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            rows.Add((
                await reader.GetFieldValueAsync<Guid>(0, token),
                await reader.GetFieldValueAsync<Guid>(1, token),
                await reader.GetFieldValueAsync<Guid>(2, token),
                await reader.GetFieldValueAsync<long>(3, token)));
        }

        return rows;
    }

    internal async Task<string> DumpDatabaseTextAsync()
    {
        var tables = new[]
        {
            "healing_llm_call", "ai_credit_entry", "ai_transfer_intent", "audit_log", "healing_redaction_report",
            "cross_border_transfer_evidence", "ai_credit_account", "ai_credit_open_reserve", "ai_spend_global",
            "usage_ledger_entry", "healing_llm_budget", "healing_switch", "healing_optin",
        };
        var builder = new StringBuilder();
        foreach (var table in tables)
        {
            builder.Append(await ScalarAsync<string>(
                $"select coalesce(string_agg(row_to_json(t)::text, ' '), '') from public.{table} t"));
            builder.Append('\n');
        }

        return builder.ToString();
    }

    internal string LogText() =>
        string.Join("\n", Capture.Entries.SelectMany(entry => entry.Texts));
}
