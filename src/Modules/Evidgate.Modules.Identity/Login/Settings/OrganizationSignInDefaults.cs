using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.Modules.Identity.Contracts;

namespace Evidgate.Modules.Identity.Login.Settings;

/// <summary>
/// <see cref="IOrganizationSignInDefaults"/> over the live platform settings: the committed revision read at this
/// call; when that cannot be read, the revision this process last applied; when it never applied one, on (the
/// setting's baseline, so a host that never bootstrapped the group still creates organizations that work).
/// </summary>
internal sealed class OrganizationSignInDefaults(IPlatformSettings settings) : IOrganizationSignInDefaults
{
    /// <inheritdoc />
    public async ValueTask<bool> MagicLinkEnabledAsync(CancellationToken cancellationToken)
    {
        var snapshot = await settings
            .RequireFreshAsync(MagicLinkDefaultSettings.Group, cancellationToken)
            .ConfigureAwait(false)
            ?? await settings
                .CurrentAsync(MagicLinkDefaultSettings.Group, cancellationToken)
                .ConfigureAwait(false);

        return snapshot?.GetBoolean(MagicLinkDefaultSettings.DefaultEnabled) ?? true;
    }
}
