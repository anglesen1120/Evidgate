using System.Globalization;
using Evidgate.Modules.Healing.Domain;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.AiCreditTestWorld;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The database side of the credit tables: append-only entries, the balance fold and its guards, one settlement per
/// reserve, grants, tenant isolation, checks and purge order.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AiCreditSchemaTests
{
    private readonly PostgresTenancyFixture _fixture;

    public AiCreditSchemaTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task AiCreditEntry_UpdateDelete_Rejected()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        var entry = await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 10));
        var id = entry.EntryId.ToString("D");

        // The app role lacks the privilege; the trigger then refuses the owner too, and a delete by anyone but the owner.
        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            (await scope.CaptureErrorAsync($"update public.ai_credit_entry set amount_micro = 99 where id = '{id}'"))
                .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        }

        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            (await scope.CaptureErrorAsync($"delete from public.ai_credit_entry where id = '{id}'"))
                .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        }

        await using (var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database), world.Org))
        {
            (await owner.CaptureErrorAsync($"update public.ai_credit_entry set reason = 'edit' where id = '{id}'"))
                .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        }

        await using (var worker = await TenantScope.BeginAsync(_fixture.WorkerConnectionString(world.Database), world.Org))
        {
            (await worker.CaptureErrorAsync($"delete from public.ai_credit_entry where id = '{id}'"))
                .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        }

        // A role that holds the privilege but is not the owner reaches the trigger and is refused; the owner may erase.
        var superuserDelete = await Should.ThrowAsync<PostgresException>(() =>
            _fixture.ExecuteAsync(world.Database, $"delete from public.ai_credit_entry where id = '{id}'"));
        superuserDelete.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        (await world.CountAsync("ai_credit_entry")).ShouldBe(1);

        await using (var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database), world.Org))
        {
            (await owner.ExecuteAsync($"delete from public.ai_credit_entry where id = '{id}'")).ShouldBe(1);
        }

        (await _fixture.HasTablePrivilegeAsync(world.Database, "evidgate_app", "ai_credit_entry", "UPDATE")).ShouldBeFalse();
        (await _fixture.HasTablePrivilegeAsync(world.Database, "evidgate_app", "ai_credit_entry", "DELETE")).ShouldBeFalse();
        (await _fixture.HasTablePrivilegeAsync(world.Database, "evidgate_app", "ai_credit_account", "DELETE")).ShouldBeFalse();
    }

    [Fact]
    public async Task AppRole_CanMoveOnlyTheBalanceColumnsOfAnAccount_AndCanStillLockTheRow()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 10));

        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            (await scope.CaptureErrorAsync($"update public.ai_credit_account set org_id = org_id, created_at = now() where org_id = '{world.Org:D}'"))
                .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        }

        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            (await scope.ScalarAsync<long>($"select balance_micro from public.ai_credit_account where org_id = '{world.Org:D}' for update"))
                .ShouldBe(10);
        }
    }

    [Fact]
    public async Task AccountGuards_RefuseDirectBalanceChanges_AndANonZeroAppInsert()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        await using var other = await AiCreditTestWorld.StartAsync(_fixture);
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 10));

        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            (await scope.CaptureErrorAsync($"update public.ai_credit_account set balance_micro = balance_micro + 1 where org_id = '{world.Org:D}'"))
                .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        }

        // A refused statement aborts its transaction, so each refusal has its own scope.
        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            (await scope.CaptureErrorAsync($"update public.ai_credit_account set reserved_micro = reserved_micro + 1 where org_id = '{world.Org:D}'"))
                .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        }

        // Positive control: an update that changes neither part passes the guard.
        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            (await scope.ExecuteAsync($"update public.ai_credit_account set balance_micro = balance_micro where org_id = '{world.Org:D}'"))
                .ShouldBe(1);
        }

        // The owner is bound by the same guard: only the nested entry trigger moves a balance.
        await using (var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database), world.Org))
        {
            (await owner.CaptureErrorAsync($"update public.ai_credit_account set balance_micro = 999 where org_id = '{world.Org:D}'"))
                .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        }

        // A new account starts empty: the app role may insert a zero one, never a funded one.
        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), other.Org))
        {
            (await scope.CaptureErrorAsync($"insert into public.ai_credit_account (id, org_id, balance_micro) values ('{Guid.CreateVersion7():D}', '{other.Org:D}', 100)"))
                .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        }

        // A refused statement aborts its transaction, so the zero account needs its own.
        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), other.Org))
        {
            (await scope.ExecuteAsync($"insert into public.ai_credit_account (id, org_id, balance_micro) values ('{Guid.CreateVersion7():D}', '{other.Org:D}', 0)"))
                .ShouldBe(1);
        }

        (await world.AccountIsFoldAsync()).ShouldBe("10|0");
    }

    [Fact]
    public async Task Tenants_SeeOnlyTheirOwnRows_AndCannotForgeAnEntryIntoAnother()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        await using var other = await AiCreditTestWorld.StartAsync(_fixture);
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 10));
        var account = await _fixture.ScalarAsync<Guid>(world.Database, $"select id from public.ai_credit_account where org_id = '{world.Org:D}'");
        var app = _fixture.AppConnectionString(world.Database);

        await using (var scope = await TenantScope.BeginAsync(app, other.Org))
        {
            (await scope.ScalarAsync<long>("select count(*) from public.ai_credit_entry")).ShouldBe(0);
            (await scope.ScalarAsync<long>("select count(*) from public.ai_credit_account")).ShouldBe(0);
        }

        // Another tenant's scope naming this tenant's org id breaks the row policy; naming its own org but this account breaks the key.
        await using (var scope = await TenantScope.BeginAsync(app, other.Org))
        {
            (await scope.CaptureErrorAsync(InsertGrant(world.Org, account))).SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        }

        await using (var scope = await TenantScope.BeginAsync(app, other.Org))
        {
            (await scope.CaptureErrorAsync(InsertGrant(other.Org, account))).SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        }
    }

    [Theory]
    [InlineData("'grant', 0, null", PostgresErrorCodes.CheckViolation)]
    [InlineData("'grant', -5, null", PostgresErrorCodes.CheckViolation)]
    [InlineData("'adjust', 0, null", PostgresErrorCodes.CheckViolation)]
    [InlineData("'reserve', 5, null", PostgresErrorCodes.CheckViolation)]
    [InlineData("'bogus', 5, null", PostgresErrorCodes.CheckViolation)]
    public async Task Entry_Checks_RefuseBadShapes(string kindAmountCall, string sqlState)
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 10));
        var account = await _fixture.ScalarAsync<Guid>(world.Database, $"select id from public.ai_credit_account where org_id = '{world.Org:D}'");

        await using var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org);
        (await scope.CaptureErrorAsync(InsertWith(world.Org, account, kindAmountCall, "sha256:" + new string('a', 64)))).SqlState.ShouldBe(sqlState);
    }

    [Fact]
    public async Task Entry_Checks_RefuseABadHash_ACallOnAGrant_AndAReserveWithoutAProject()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 10));
        var account = await _fixture.ScalarAsync<Guid>(world.Database, $"select id from public.ai_credit_account where org_id = '{world.Org:D}'");
        var call = await world.SeedCallAsync();

        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            (await scope.CaptureErrorAsync(InsertWith(world.Org, account, "'grant', 5, null", "md5:abc"))).SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        }

        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            (await scope.CaptureErrorAsync(InsertWith(world.Org, account, $"'grant', 5, '{call:D}'", "sha256:" + new string('a', 64))))
                .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        }

        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            (await scope.CaptureErrorAsync(InsertWith(world.Org, account, $"'reserve', 5, '{call:D}'", "sha256:" + new string('a', 64), project: null)))
                .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        }

        (await world.AccountIsFoldAsync()).ShouldBe("10|0");
    }

    [Fact]
    public async Task Settlements_RequireTheirReserve_ReleasedSize_AndACallRowForConsume_AndOneSettlementPerCall()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 1_000));
        var reserved = await world.SeedCallAsync();
        await world.AppendedAsync(world.ReserveFor(reserved, 100));
        var account = await _fixture.ScalarAsync<Guid>(world.Database, $"select id from public.ai_credit_account where org_id = '{world.Org:D}'");
        var hash = "sha256:" + new string('b', 64);

        // A consume of a call that never reserved: the call row exists, so only the reserve key can reject it.
        var noReserve = await world.SeedCallAsync();
        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            var error = await scope.CaptureErrorAsync(InsertSettlement(world.Org, account, world.Project, "consume", 50, 100, noReserve, hash));
            error.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
            error.ConstraintName.ShouldBe("ai_credit_entry_settles_reserve_fk");
        }

        // A released size that is not the reserve's hold fails the same key.
        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            var error = await scope.CaptureErrorAsync(InsertSettlement(world.Org, account, world.Project, "consume", 50, 90, reserved, hash));
            error.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
            error.ConstraintName.ShouldBe("ai_credit_entry_settles_reserve_fk");
        }

        // A released size below the consumed amount is refused by the entry check.
        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            (await scope.CaptureErrorAsync(InsertSettlement(world.Org, account, world.Project, "consume", 60, 50, reserved, hash)))
                .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        }

        // A consume without a healing call row is refused: its generated consume_call_id points at nothing.
        var callless = Guid.CreateVersion7();
        await world.AppendedAsync(world.ReserveFor(callless, 100));
        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            var error = await scope.CaptureErrorAsync(InsertSettlement(world.Org, account, world.Project, "consume", 50, 100, callless, hash));
            error.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
            error.ConstraintName.ShouldBe("ai_credit_entry_consume_call_fk");
        }

        // One settlement per reserve: a consume lands, then a refund of the same reserve is refused.
        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            (await scope.ExecuteAsync(InsertSettlement(world.Org, account, world.Project, "consume", 40, 100, reserved, hash))).ShouldBe(1);
            await scope.CommitAsync();
        }

        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            var error = await scope.CaptureErrorAsync(InsertSettlement(world.Org, account, world.Project, "refund", 100, 100, reserved, hash));
            error.SqlState.ShouldBe(PostgresErrorCodes.UniqueViolation);
            error.ConstraintName.ShouldBe("ai_credit_entry_call_settlement_key");
        }

        // grant 1000; two reserves -200 reserved; consume releases 100 and spends 40 -> available 860, reserved 100.
        (await world.AccountIsFoldAsync()).ShouldBe("860|100");
    }

    [Fact]
    public async Task Purge_BeforeConsumeIsRefusedByTheConsumeCallKey_AndARefundedReserveNeedsNoCallRow()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 100));
        var refunded = await world.SeedCallAsync();
        var consumed = await world.SeedCallAsync();
        await world.AppendedAsync(world.ReserveFor(refunded, 10));
        await world.AppendedAsync(world.ReserveFor(consumed, 10));
        await world.AppendedAsync(ForCall(CreditEntryKind.Consume, 5, consumed));

        var purge = await Should.ThrowAsync<PostgresException>(() =>
            _fixture.ExecuteAsync(world.Database, $"delete from public.healing_llm_call where id = '{consumed:D}'"));
        purge.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        purge.ConstraintName.ShouldBe("ai_credit_entry_consume_call_fk");

        await _fixture.ExecuteAsync(world.Database, $"delete from public.healing_llm_call where id = '{refunded:D}'");
        (await world.AccountIsFoldAsync()).ShouldBe("85|10");
    }

    private static string InsertGrant(Guid org, Guid account) =>
        InsertWith(org, account, "'grant', 5, null", "sha256:" + new string('a', 64));

    private static string InsertWith(Guid org, Guid account, string kindAmountCall, string hash, Guid? project = null) =>
        $"""
        insert into public.ai_credit_entry (id, org_id, account_id, project_id, kind, amount_micro, call_id, billing_key, payload_hash, actor)
        values ('{Guid.NewGuid():D}', '{org:D}', '{account:D}', {(project is { } p ? $"'{p:D}'" : "null")}, {kindAmountCall.Split(',')[0]}, {kindAmountCall.Split(',')[1]},
                {kindAmountCall.Split(',')[2]}, 'k-{Guid.NewGuid():N}', '{hash}', 'test')
        """;

    private static string InsertSettlement(Guid org, Guid account, Guid project, string kind, long amount, long released, Guid call, string hash) =>
        $"""
        insert into public.ai_credit_entry
          (id, org_id, account_id, project_id, kind, amount_micro, released_micro, call_id, billing_key, payload_hash, actor)
        values
          ('{Guid.CreateVersion7():D}', '{org:D}', '{account:D}', '{project:D}', '{kind}', {amount.ToString(CultureInfo.InvariantCulture)},
           {released.ToString(CultureInfo.InvariantCulture)}, '{call:D}', 'k-{Guid.NewGuid():N}', '{hash}', 'test')
        """;
}
