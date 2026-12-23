using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Notifications;

/// <summary>Resolves the two secrets the configuration binder must never see.</summary>
internal sealed class NotificationOptionsSecretPostConfigure(ISecretProvider secrets)
    : IPostConfigureOptions<NotificationOptions>
{
    public void PostConfigure(string? name, NotificationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.SuppressionPepper = secrets.GetSecret(SecretNames.NotificationSuppressionPepper);
        options.ResendWebhookSecret = secrets.GetSecret(SecretNames.ResendWebhookSecret);
    }
}
