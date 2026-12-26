using Shouldly;
using Xunit;

namespace Hosts.IntegrationTests.SecretCanary;

/// <summary>
/// The audit trail of each secret exists (so a rotation or a revoke can be traced) and holds no value. The value
/// half is also covered by the database scan; this test names the rows it expects so a missing event is red.
/// </summary>
[Trait("Category", "Docker")]
[Collection(SecretCanaryCollection.Name)]
public sealed class SecretCanaryAuditTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Platform_operator_audit_has_the_stage_and_publish_rows_of_the_ai_key_without_a_value()
    {
        var world = await CanaryWorldHolder.GetAsync(postgres);

        (await world.CountAsync("select count(*) from public.platform_operator_audit where action = 'platform_setting.secret.stage'"))
            .ShouldBeGreaterThanOrEqualTo(3, "one stage row per published secret: AI, mail and sign-in");
        (await world.CountAsync("select count(*) from public.platform_operator_audit where action = 'platform_setting.publish'"))
            .ShouldBeGreaterThanOrEqualTo(3);
        var rows = await world.QueryAsync("select a::text from public.platform_operator_audit a");
        CanaryScan.FindInTexts(rows.Select(row => (string)row[0]!), world.Ledger.Canaries).Distinct().ShouldBeEmpty();
    }

    [Theory]
    [InlineData("tracker.connection.connect")]
    [InlineData("webhook_endpoint.create")]
    [InlineData("webhook_endpoint.delete")]
    [InlineData("ingest_token.create")]
    [InlineData("ingest_token.rotate")]
    [InlineData("ingest_token.revoke")]
    [InlineData("api_token.create")]
    [InlineData("api_token.revoke")]
    [InlineData("service_identity.create")]
    [InlineData("service_identity.revoke")]
    public async Task Org_audit_has_a_row_for_the_action_and_it_carries_no_value(string action)
    {
        var world = await CanaryWorldHolder.GetAsync(postgres);

        var rows = await world.QueryAsync("select a::text from public.audit_log a where a.action = @action", ("action", action));

        rows.Count.ShouldBeGreaterThan(0, $"no {action} row was written");
        CanaryScan.FindInTexts(rows.Select(row => (string)row[0]!), world.Ledger.Canaries).Distinct().ShouldBeEmpty();
    }
}
