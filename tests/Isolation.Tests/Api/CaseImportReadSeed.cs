using Npgsql;

namespace Isolation.Tests.Api;

internal static class CaseImportReadSeed
{
    // Two pending identities: the resolve probe decides the first, the pending list still holds the second.
    internal static async Task<IReadOnlyList<Guid>> SeedAsync(string connectionString, Guid org, Guid project, CancellationToken token)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        await using (var scope = new NpgsqlCommand("select set_config('evidgate.org_id', @org, true)", connection, transaction))
        {
            scope.Parameters.AddWithValue("org", org.ToString("D"));
            await scope.ExecuteScalarAsync(token);
        }

        var ids = new List<Guid> { Guid.CreateVersion7(), Guid.CreateVersion7() };
        foreach (var id in ids)
        {
            await using var insert = new NpgsqlCommand(
                "insert into public.case_import_identity (id, org_id, project_id, producer_id, suite_key, name_hash, display_name) "
                + "values (@id, @org, @project, 'jest-json', 'isolation', @hash, 'isolation identity')",
                connection,
                transaction);
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("org", org);
            insert.Parameters.AddWithValue("project", project);
            insert.Parameters.AddWithValue("hash", $"sha256:{id:N}{id:N}");
            await insert.ExecuteNonQueryAsync(token);
        }

        await transaction.CommitAsync(token);
        return ids;
    }
}
