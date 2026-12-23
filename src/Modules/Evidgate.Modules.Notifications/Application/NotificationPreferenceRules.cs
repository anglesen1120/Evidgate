using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;

namespace Evidgate.Modules.Notifications.Application;

/// <summary>The refusals the preference routes share.</summary>
internal static class NotificationPreferenceRules
{
    internal static Error NotFound => Error.NotFound("no organization with that id is visible to this tenant");

    internal static Error UnknownCategory => Error.Invalid(
        "only the quota_warning category can be changed",
        [new ErrorDetail("/category", "invalid")]);
}
