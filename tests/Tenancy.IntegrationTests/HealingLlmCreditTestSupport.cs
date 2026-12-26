using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Domain;
using Evidgate.Modules.Usage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Shared wiring for the gateway's AI credit: the minimal hosts compose the usage ledger and a principal accessor so
/// <see cref="AiCreditWriter"/> resolves, and worlds grant their tenant's account through the real writer.
/// </summary>
internal static class HealingLlmCreditTestSupport
{
    /// <summary>The default grant per world: enough credit for a test's calls and its retries.</summary>
    internal const long DefaultGrantMicro = 100_000_000_000;

    /// <summary>Registers the usage ledger, logging and a principal accessor for a minimal gateway host.</summary>
    internal static IServiceCollection AddHealingCreditSupport(this IServiceCollection services)
    {
        services.AddLogging();
        services.AddUsageModule();
        services.TryAddSingleton<IRequestPrincipalAccessor>(new RequestPrincipalAccessor());
        return services;
    }

    /// <summary>Grants <paramref name="amountMicro"/> to the org's account through the real credit writer.</summary>
    internal static async Task GrantAsync(
        IServiceProvider provider,
        Guid orgId,
        Guid projectId,
        long amountMicro = DefaultGrantMicro)
    {
        await using var services = provider.CreateAsyncScope();
        var scopes = services.ServiceProvider.GetRequiredService<ITenantScopeFactory>();
        await using var scope = await scopes.BeginAsync(orgId, projectId, false, TestContext.Current.CancellationToken);
        var writer = services.ServiceProvider.GetRequiredService<AiCreditWriter>();
        var granted = await writer.AppendAsync(
            orgId,
            new CreditEntryRequest(CreditEntryKind.Grant, amountMicro, null, $"grant-{Guid.NewGuid():N}", null),
            TestContext.Current.CancellationToken).ConfigureAwait(false);
        if (granted.IsSuccess == false)
        {
            throw new InvalidOperationException($"the test credit grant failed: {granted.Error}");
        }

        await scope.CommitAsync(TestContext.Current.CancellationToken);
    }
}

/// <summary>Seams the DB-less gateway cases share.</summary>
internal static class HealingLlmTestSeams
{
    /// <summary>A secret provider whose provider key is present, so only the case under test can refuse.</summary>
    internal static ISecretProvider ReadableKey() => new FixedKey();

    /// <summary>A substituted database whose entries claim no spend alert, unlike its other scalar answers.</summary>
    internal static void NoAlertClaimed(ITenantDb db) =>
        db.ScalarAsync<string?>(
                Arg.Is<string>(sql => sql.Contains("ai_spend_alert", StringComparison.Ordinal)),
                Arg.Any<object?>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>(null));

    /// <summary>The catalog of a deployment that listed no model: every call holds the adapter's default.</summary>
    internal static AiModelCatalog Catalog() =>
        new(Options.Create(new AiModelCatalogOptions()), Options.Create(new HealingProviderOptions()));

    /// <summary>An admission under no ceiling with the configured key, so only the case under test can refuse.</summary>
    internal static IAiCallAdmission Admission() =>
        new OpenAdmission(AiCallAdmission.FlatAttemptMicro(new HealingLlmOptions()));

    private sealed class OpenAdmission(long attemptMicro) : IAiCallAdmission
    {
        public Task<(AiAdmission? Admission, string? Refusal)> AdmitAsync(string model, CancellationToken cancellationToken) =>
            Task.FromResult<(AiAdmission?, string?)>((new AiAdmission(long.MaxValue, attemptMicro, null), null));

        public Task<long?> CapMicroAsync(CancellationToken cancellationToken) => Task.FromResult<long?>(long.MaxValue);
    }

    private sealed class FixedKey : ISecretProvider
    {
        public ValueTask<string?> GetSecretAsync(string name, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<string?>("test-provider-key");
    }
}

/// <summary>
/// A credit meter for the DB-less gateway cases: it answers in memory and never touches the substituted database, so
/// those cases keep measuring the budget and attempt statements alone.
/// </summary>
internal sealed class HealingLlmFakeCreditMeter : IAiCreditMeter
{
    internal int ReserveCount { get; private set; }

    internal List<(Guid OrgId, Guid CallId, long Reserved, long Consumed)> Settlements { get; } = [];

    public ValueTask<Result<CreditAppendOutcome>> ReserveAsync(
        Guid orgId,
        Guid projectId,
        Guid callId,
        long amountMicro,
        CancellationToken ct)
    {
        ReserveCount++;
        return ValueTask.FromResult(Result.Success(new CreditAppendOutcome(Guid.CreateVersion7(), false, 0, amountMicro)));
    }

    public ValueTask<bool> SettleAsync(
        Guid orgId,
        Guid callId,
        long reservedMicro,
        long consumedMicro,
        long platformMicro,
        CancellationToken ct)
    {
        Settlements.Add((orgId, callId, reservedMicro, consumedMicro));
        return ValueTask.FromResult(true);
    }
}
