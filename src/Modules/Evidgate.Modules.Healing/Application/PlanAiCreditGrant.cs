using Evidgate.Modules.Healing.Domain;
using Evidgate.Modules.Usage.Contracts;

namespace Evidgate.Modules.Healing.Application;

/// <inheritdoc />
internal sealed class PlanAiCreditGrant(AiCreditWriter writer) : IPlanAiCreditGrant
{
    /// <inheritdoc />
    public async Task GrantAtSignUpAsync(Guid organizationId, long amountMicro, CancellationToken cancellationToken)
    {
        var appended = await writer.AppendAsync(
                organizationId,
                new CreditEntryRequest(CreditEntryKind.Grant, amountMicro, CallId: null, "sign-up", "free plan at sign-up"),
                cancellationToken)
            .ConfigureAwait(false);

        if (!appended.IsSuccess)
        {
            throw new InvalidOperationException("the sign-up credit grant was refused: " + appended.Error!.Code);
        }
    }
}
