using System.Globalization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Domain;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Orchestrator.Application.AgentPools;

/// <summary>The refusals of the agent pool routes; none carries capability text.</summary>
internal static class AgentPoolErrors
{
    /// <summary>The one 404: another organization's id answers like an unknown one.</summary>
    internal static Error NotFound => Error.NotFound("no agent pool with that id is visible to this tenant");

    internal static Error Exists => Error.Conflict(
        ApiErrorCode.AgentPoolExists,
        "the organization already has an agent pool with that key",
        [new ErrorDetail("/pool_key", "taken")]);

    internal static Error TooMany => Error.Invalid(
        string.Create(CultureInfo.InvariantCulture, $"an organization holds at most {AgentPoolRules.MaxPerOrg} agent pools"),
        [new ErrorDetail("/pool_key", "too_many_pools")]);

    internal static Error Stale(int currentVersion) => new(
        ApiErrorCode.PreconditionFailed,
        string.Create(CultureInfo.InvariantCulture, $"the agent pool changed since it was read (current version {currentVersion})"),
        StatusCodes.Status412PreconditionFailed,
        Retryable: false,
        Details:
        [
            new ErrorDetail("/If-Match", "stale"),
            new ErrorDetail("/version", currentVersion.ToString(CultureInfo.InvariantCulture)),
        ]);
}
