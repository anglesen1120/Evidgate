using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class HealingLlmGatewayTests
{
    private static async Task<CreditSnapshot> ReadCreditSnapshotAsync(World world)
    {
        await using var services = world.Provider.CreateAsyncScope();
        var scopes = services.ServiceProvider.GetRequiredService<ITenantScopeFactory>();
        await using var scope = await scopes.BeginAsync(
            world.Org,
            world.Project,
            readOnlyTransaction: true,
            TestContext.Current.CancellationToken);
        var db = services.ServiceProvider.GetRequiredService<ITenantDb>();
        var token = TestContext.Current.CancellationToken;
        var account = await db.QuerySingleOrDefaultAsync<CreditAccountRow>(
            """select balance_micro as "BalanceMicro", reserved_micro as "ReservedMicro" from public.ai_credit_account""",
            null,
            token);
        var entries = await db.QueryAsync<CreditEntryRow>(
            """select kind, amount_micro as "AmountMicro", call_id as "CallId" from public.ai_credit_entry order by created_at, id""",
            null,
            token);
        var ledger = await db.QueryAsync<CreditLedgerRow>(
            """select unit from public.usage_ledger_entry where metric = 'ai_credit' order by created_at, id""",
            null,
            token);
        return new CreditSnapshot(
            account?.BalanceMicro ?? 0,
            account?.ReservedMicro ?? 0,
            account is not null,
            entries.ToList(),
            ledger.ToList());
    }

    private static void AssertAccountIsFold(CreditSnapshot snapshot)
    {
        snapshot.HasAccount.ShouldBeTrue();
        var fold = FoldEntries(snapshot.Entries);
        (snapshot.BalanceMicro, snapshot.ReservedMicro).ShouldBe(fold);
    }

    private static (long Available, long Reserved) FoldEntries(IReadOnlyList<CreditEntryRow> entries)
    {
        var balance = new CreditBalance(0, 0);
        var reserves = new Dictionary<Guid, long>();
        foreach (var entry in entries)
        {
            var kind = Enum.GetValues<CreditEntryKind>().Single(candidate => CreditMath.Wire(candidate) == entry.Kind);
            long? released = null;
            if (entry.CallId is { } call && kind is CreditEntryKind.Consume or CreditEntryKind.Refund)
            {
                released = reserves[call];
            }
            else if (entry.CallId is { } callId && kind == CreditEntryKind.Reserve)
            {
                reserves[callId] = entry.AmountMicro;
            }

            CreditMath.TryApply(balance, kind, entry.AmountMicro, out var next, released).ShouldBeTrue(
                $"the stored entry {entry.Kind} {entry.AmountMicro} must fold without a negative balance");
            balance = next;
        }

        return (balance.AvailableMicro, balance.ReservedMicro);
    }

    private sealed record CreditAccountRow(long BalanceMicro, long ReservedMicro);
    private sealed record CreditEntryRow(string Kind, long AmountMicro, Guid? CallId);
    private sealed record CreditLedgerRow(string Unit);
    private sealed record CreditSnapshot(
        long BalanceMicro,
        long ReservedMicro,
        bool HasAccount,
        IReadOnlyList<CreditEntryRow> Entries,
        IReadOnlyList<CreditLedgerRow> Ledger);
}
