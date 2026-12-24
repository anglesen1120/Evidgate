using System.Net;
using System.Text.Json;
using Isolation.Tests.Api;
using Npgsql;
using Shouldly;
using Xunit;

namespace Isolation.Tests;

/// <summary>A release decision carrying manual inputs stays behind the tenant boundary like every other row.</summary>
[Collection(ApiIsolationSuite.Name)]
[Trait("Category", "Docker")]
public sealed class ReleaseDecisionIsolationTests(ApiIsolationFixture fixture)
{
    [Fact]
    public async Task ReleaseDecision_ManualOtherOrg_404()
    {
        var world = fixture.World;
        var project = world.Acme.Projects[0];
        var release = project.ReleaseId;
        var decision = Guid.CreateVersion7();
        const string manualInputs = """{"selector_hash":null,"selector_resolved":true,"bound_exceeded":false,"required_cases":[],"revisions":[]}""";
        await using (var connection = new NpgsqlConnection(fixture.OwnerConnectionString))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var insert = new NpgsqlCommand(
                """
                insert into public.release_decision
                  (id, org_id, release_id, policy_revision_id, component_evaluations, completeness, decision, reasons,
                   inputs_hash, manual_inputs, manual_inputs_hash)
                values
                  (@id, @org_id, @release_id, @policy_revision_id, '[]'::jsonb, 'incomplete', 'INCONCLUSIVE',
                   array['manual_evidence_missing'], @inputs_hash, @manual_inputs::jsonb, @manual_hash)
                """,
                connection);
            insert.Parameters.AddWithValue("id", decision);
            insert.Parameters.AddWithValue("org_id", world.Acme.Id);
            insert.Parameters.AddWithValue("release_id", release);
            insert.Parameters.AddWithValue("policy_revision_id", project.PolicyRevisionId);
            insert.Parameters.AddWithValue("inputs_hash", "sha256:" + new string('a', 64));
            insert.Parameters.AddWithValue("manual_inputs", manualInputs);
            insert.Parameters.AddWithValue("manual_hash", "sha256:" + new string('b', 64));
            await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        using var foreign = fixture.MemberClient(world.Acme2.Admin, world.Acme2.Id);
        using var foreignResponse = await foreign.GetAsync($"/v1/releases/{release:D}/decision", TestContext.Current.CancellationToken);
        foreignResponse.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var refused = await foreignResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using (var envelope = JsonDocument.Parse(refused))
        {
            envelope.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("not_found");
        }

        refused.ShouldNotContain(decision.ToString("D"));
        refused.ShouldNotContain("manual_inputs");

        using var own = fixture.MemberClient(world.Acme.Admin, world.Acme.Id);
        using var ownResponse = await own.GetAsync($"/v1/releases/{release:D}/decision", TestContext.Current.CancellationToken);
        ownResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await ownResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        document.RootElement.GetProperty("status").GetString().ShouldBe("aggregated");
        document.RootElement.GetProperty("manual_inputs").GetArrayLength().ShouldBe(0);
    }
}
