using System.ComponentModel.DataAnnotations;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Usage.Contracts;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Usage.Application.Plans;

/// <summary>Which plan a self-made organization takes. Bound from <c>EVIDGATE:SignUp</c>, validated at boot.</summary>
internal sealed class SignUpPlanOptions
{
    /// <summary>Configuration section bound to <c>EVIDGATE__SIGNUP__*</c>.</summary>
    public const string SectionName = "EVIDGATE:SignUp";

    /// <summary>The code of the published plan; sign-up is refused while no plan has it.</summary>
    [RegularExpression(@"\A[a-z][a-z0-9-]{0,62}\z",
        ErrorMessage = "EVIDGATE__SIGNUP__FREEPLANCODE must be a plan code")]
    public string FreePlanCode { get; init; } = "free";
}

/// <inheritdoc />
internal sealed class FreePlanAssigner(ITenantDb db, IOptions<SignUpPlanOptions> options, IPlanAiCreditGrant credit)
    : IFreePlanAssigner
{
    /// <inheritdoc />
    public async Task<Guid?> AssignAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var row = await db.QuerySingleOrDefaultAsync<Assigned>(
                "select outcome, plan_revision_id, ai_credit_limit_micro "
                + "from evidgate.usage_plan_assign_sign_up(@org_id, @code, @id)",
                new { org_id = organizationId, code = options.Value.FreePlanCode, id = Guid.CreateVersion7() },
                cancellationToken)
            .ConfigureAwait(false);

        if (row is not { Outcome: "assigned" })
        {
            return null;
        }

        // Without this the workspace holds no credit account and every generation is refused.
        if (row.AiCreditLimitMicro is > 0 and { } allowance)
        {
            await credit.GrantAtSignUpAsync(organizationId, allowance, cancellationToken).ConfigureAwait(false);
        }

        return row.PlanRevisionId;
    }

    private sealed record Assigned(string Outcome, Guid? PlanRevisionId, long? AiCreditLimitMicro);
}
