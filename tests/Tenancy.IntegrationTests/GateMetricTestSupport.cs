using System.Globalization;

namespace Tenancy.IntegrationTests;

/// <summary>Shared seeding helpers for gate metric tests: rows go in through the writer definer as the sweep role.</summary>
internal static class GateMetricTestSupport
{
    internal static string RowJson(
        Guid id,
        string metric,
        decimal? value = null,
        string? reason = null,
        string gate = "g1",
        string periodStart = "2025-01-06",
        string periodEnd = "2025-01-13",
        decimal? numerator = null,
        decimal? denominator = null,
        string sampleCountsJson = "{\"external_filter\":\"not_configured\"}",
        int metricVersion = 1) =>
        $$"""
        {"id":"{{id:D}}","gate":"{{gate}}","metric":"{{metric}}","period_start":"{{periodStart}}",
         "period_end":"{{periodEnd}}","numerator":{{Number(numerator)}},"denominator":{{Number(denominator)}},
         "value":{{Number(value)}},"unavailable_reason":{{Text(reason)}},
         "sample_counts":{{sampleCountsJson}},"metric_version":{{metricVersion}}}
        """;

    internal static async Task<int> InsertViaDefinerAsync(
        PostgresTenancyFixture fixture,
        string database,
        params string[] rowsJson)
    {
        await using var connection = await fixture.OpenSuperuserAsync(database);
        await using (var setRole = connection.CreateCommand())
        {
            setRole.CommandText = "set role evidgate_worker_sched";
            await setRole.ExecuteNonQueryAsync();
        }

        if (rowsJson.Length == 0)
        {
            throw new ArgumentException("at least one row is required", nameof(rowsJson));
        }

        await using var command = connection.CreateCommand();
        command.CommandText = "select evidgate.record_gate_metric_snapshot(@rows::jsonb)";
        command.Parameters.AddWithValue("rows", "[" + string.Join(",", rowsJson) + "]");
        return Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    internal static async Task ExecuteAsRoleAsync(
        PostgresTenancyFixture fixture,
        string database,
        string role,
        string sql)
    {
        await using var connection = await fixture.OpenSuperuserAsync(database);
        await using (var setRole = connection.CreateCommand())
        {
            setRole.CommandText = $"set role {role}";
            await setRole.ExecuteNonQueryAsync();
        }

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    internal static async Task<T> ScalarAsRoleAsync<T>(
        PostgresTenancyFixture fixture,
        string database,
        string role,
        string sql)
    {
        await using var connection = await fixture.OpenSuperuserAsync(database);
        await using (var setRole = connection.CreateCommand())
        {
            setRole.CommandText = $"set role {role}";
            await setRole.ExecuteNonQueryAsync();
        }

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? default! : (T)value;
    }

    private static string Number(decimal? value) =>
        value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : "null";

    private static string Text(string? value) =>
        value is null ? "null" : "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}
