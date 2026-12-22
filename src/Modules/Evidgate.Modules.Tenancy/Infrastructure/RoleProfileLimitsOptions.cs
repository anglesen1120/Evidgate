using System.ComponentModel.DataAnnotations;

namespace Evidgate.Modules.Tenancy.Infrastructure;

/// <summary>
/// The tenant ceiling of custom role profiles. Bound from <c>EVIDGATE:Tenancy:RoleProfiles</c> and validated at
/// boot, so the owner can tighten or loosen it with a configuration change rather than a migration.
/// </summary>
internal sealed class RoleProfileLimitsOptions
{
    /// <summary>Configuration section bound to <c>EVIDGATE__TENANCY__ROLEPROFILES__*</c>.</summary>
    public const string SectionName = "EVIDGATE:Tenancy:RoleProfiles";

    /// <summary>
    /// Custom role profiles one organization may hold across all its projects, retired ones included.
    /// </summary>
    [Range(1, 100000, ErrorMessage = "EVIDGATE__TENANCY__ROLEPROFILES__MAXPERORGANIZATION must be between 1 and 100000")]
    public int MaxPerOrganization { get; init; } = 200;
}
