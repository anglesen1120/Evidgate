using System.Net;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringGeneratedScriptIntegrationTests
{
    [Fact]
    public async Task ApproveRetireRace_RetireCommitsFirst_ApproveAnswers409AndNoRevisionIsWritten()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(dedicatedDatabase: database);
        var approvedCase = await SeedApprovedCaseWithEnvironmentAsync(world);
        var script = await RegisterBoundScriptAsync(world, approvedCase, "race-retire-first");
        var version = await MakeFlakyAsync(world, script.ScriptId);

        await using var holder = await _fixture.OpenSuperuserAsync(world.Database);
        await using var holdTx = await holder.BeginTransactionAsync(Token);
        await LockScriptRowAsync(holder, holdTx, script.ScriptId);

        var retire = Task.Run(
            () => RetireScriptRequestAsync(world, script.ScriptId, new { reason = "superseded" }), Token);
        await WaitForLockWaitersAsync(world, 1);
        var approve = Task.Run(() => ApproveAsync(world, script.ScriptId, script.ContentHash, ifMatch: Version(version)), Token);
        await WaitForLockWaitersAsync(world, 2);
        await holdTx.CommitAsync(Token);

        var retireAnswer = await retire;
        var approveAnswer = await approve;
        retireAnswer.Status.ShouldBe(HttpStatusCode.OK, retireAnswer.ErrorMessage);
        retireAnswer.Text("state").ShouldBe("retired");
        retireAnswer.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();
        approveAnswer.Status.ShouldBe(HttpStatusCode.Conflict, approveAnswer.ErrorMessage);
        approveAnswer.ErrorCode.ShouldBe("invalid_transition");
        SingleDetailReason(approveAnswer).ShouldBe("script_retired");

        (await ScriptStateAsync(world, script.ScriptId)).ShouldBe("retired");
        (await CountAsync(world, "script_revision", $"script_id = '{script.ScriptId:D}'")).ShouldBe(0);
        (await AuditCountAsync(world, "authoring.script.revision_approved", script.ScriptId)).ShouldBe(0);
        (await AuditCountAsync(world, "authoring.script.retire", script.ScriptId)).ShouldBe(1);
        (await ScriptVersionAsync(world, script.ScriptId)).ShouldBe(version + 1);
    }

    [Fact]
    public async Task ApproveRetireRace_ApproveCommitsFirst_StoresRevisionThenRetireRetires()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(dedicatedDatabase: database);
        var approvedCase = await SeedApprovedCaseWithEnvironmentAsync(world);
        var script = await RegisterBoundScriptAsync(world, approvedCase, "race-approve-first");
        var version = await MakeFlakyAsync(world, script.ScriptId);
        var approver = await MembershipIdAsync(world, world.User);

        // Hold an uncommitted revision row for the same (org, script) so the real approve blocks on its insert
        // after taking the share lock on the script row; the retire then queues behind that share lock.
        var hold = await HoldConflictingRevisionAsync(world, script.ScriptId, approver);
        await using var holder = hold.Holder;
        await using var holdTx = hold.Tx;

        var approve = Task.Run(() => ApproveAsync(world, script.ScriptId, script.ContentHash, ifMatch: Version(version)), Token);
        await WaitForLockWaitersAsync(world, 1);
        var retire = Task.Run(
            () => RetireScriptRequestAsync(world, script.ScriptId, new { reason = "withdrawn" }), Token);
        await WaitForLockWaitersAsync(world, 2);
        await holdTx.RollbackAsync(Token);

        var approveAnswer = await approve;
        var retireAnswer = await retire;
        approveAnswer.Status.ShouldBe(HttpStatusCode.Created, approveAnswer.ErrorMessage);
        retireAnswer.Status.ShouldBe(HttpStatusCode.OK, retireAnswer.ErrorMessage);
        retireAnswer.Text("state").ShouldBe("retired");
        retireAnswer.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();

        (await ScriptStateAsync(world, script.ScriptId)).ShouldBe("retired");
        (await CountAsync(world, "script_revision", $"script_id = '{script.ScriptId:D}'")).ShouldBe(1);
        (await AuditCountAsync(world, "authoring.script.revision_approved", script.ScriptId)).ShouldBe(1);
        (await AuditCountAsync(world, "authoring.script.retire", script.ScriptId)).ShouldBe(1);
        (await ScriptVersionAsync(world, script.ScriptId)).ShouldBe(version + 1);
    }

    private async Task<int> MakeFlakyAsync(World world, Guid scriptId)
    {
        await SetScriptStateAsync(world, scriptId, "active");
        await SetScriptStateAsync(world, scriptId, "flaky");
        return await ScriptVersionAsync(world, scriptId);
    }

    private async Task<(NpgsqlConnection Holder, NpgsqlTransaction Tx)> HoldConflictingRevisionAsync(
        World world, Guid scriptId, Guid approver)
    {
        var holder = await _fixture.OpenSuperuserAsync(world.Database);
        var tx = await holder.BeginTransactionAsync(Token);
        await using var insert = new NpgsqlCommand(
            $"""
            insert into public.script_revision
              (id, org_id, project_id, script_id, manual_test_case_id, manual_case_version_no, test_case_id,
               content, content_hash, lint_state, approved_by)
            select gen_random_uuid(), org_id, project_id, id, manual_test_case_id, manual_case_version_no, test_case_id,
                   content, content_hash, lint_state, '{approver:D}'
              from public.generated_script
             where id = '{scriptId:D}'
            """, holder, tx);
        await insert.ExecuteNonQueryAsync(Token);
        return (holder, tx);
    }

    private static async Task LockScriptRowAsync(NpgsqlConnection holder, NpgsqlTransaction tx, Guid scriptId)
    {
        await using var command = new NpgsqlCommand(
            $"select id from public.generated_script where id = '{scriptId:D}' for no key update", holder, tx);
        await command.ExecuteScalarAsync(Token);
    }

    private async Task WaitForLockWaitersAsync(World world, int expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            var waiting = await _fixture.ScalarAsync<long>(
                world.Database,
                "select count(*) from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock'");
            if (waiting >= expected)
            {
                return;
            }

            await Task.Delay(25, Token);
        }

        throw new InvalidOperationException($"expected {expected} lock waiter(s) but saw fewer");
    }
}
