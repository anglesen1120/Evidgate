using Npgsql;

namespace Isolation.Tests.RedTeam;

/// <summary>One function call as the application role: the <c>from</c> item and its parameters.</summary>
internal sealed record DefinerCall(string From, params (string Name, object Value)[] Parameters)
{
    /// <summary>
    /// Runs the call with the tenant setting the product uses and returns each row as text, or <c>error {SqlState}</c>.
    /// A probe commits, so a write it managed to make stays visible; a positive control passes
    /// <paramref name="commit"/> false to leave the shared rows as it found them.
    /// </summary>
    public async Task<string[]> RunAsync(RedTeamFixture red, Guid? tenant, bool commit = true)
    {
        await using var scope = await TenantScope.BeginAsync(red.AppConnectionString, tenant);
        try
        {
            var rows = await scope.ScalarAsync<string[]>(
                "select coalesce(array_agg(coalesce(t::text, 'null')), '{}') from " + From + " as t", Parameters);
            if (commit)
            {
                await scope.CommitAsync();
            }

            return rows;
        }
        catch (PostgresException exception)
        {
            return ["error " + exception.SqlState];
        }
    }
}
