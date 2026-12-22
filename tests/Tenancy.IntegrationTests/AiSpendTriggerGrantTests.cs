using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The credit entry spend trigger function is a definer body no application role may execute, so the app role cannot
/// attach it as a trigger to a table of its own.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AiSpendTriggerGrantTests(PostgresTenancyFixture fixture)
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    /// <summary>Attaching the definer body as a trigger on an app-role temp table is refused with insufficient privilege.</summary>
    [Fact]
    public async Task AppRole_CannotAttachCreditEntrySpendAsTriggerToATempTable()
    {
        await using var world = await AiSpendTestWorld.StartAsync(_fixture);
        await using var app = new NpgsqlConnection(world.AppConnectionString);
        await app.OpenAsync(TestContext.Current.CancellationToken);
        await using (var create = new NpgsqlCommand("create temp table canary_target (id integer)", app))
        {
            _ = await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var attach = new NpgsqlCommand(
            """
            create trigger canary_spend
              after insert on pg_temp.canary_target
              for each row execute function evidgate.ai_credit_entry_spend()
            """,
            app);
        var refusal = await Should.ThrowAsync<PostgresException>(() =>
            attach.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
        refusal.SqlState.ShouldBe("42501");
    }
}
