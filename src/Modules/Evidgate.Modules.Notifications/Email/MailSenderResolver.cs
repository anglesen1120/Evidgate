using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Notifications.Email;

/// <summary>The sender and key one mail may leave with, and the published revision they came from; null for the deployment pair.</summary>
internal sealed record MailSenderBinding(string From, string ApiKey, Guid? RevisionId)
{
    /// <summary>Keeps the key out of anything that formats the binding.</summary>
    public override string ToString() => $"{nameof(MailSenderBinding)}(revision {RevisionId})";
}

/// <summary>Either one whole sender binding or the fixed code a refusal is reported under.</summary>
internal readonly record struct MailSenderResolution(MailSenderBinding? Binding, string? FailureCode, bool Permanent)
{
    internal static MailSenderResolution Ready(MailSenderBinding binding) => new(binding, null, false);

    internal static MailSenderResolution Refused(string failureCode, bool permanent = false) =>
        new(null, failureCode, permanent);
}

/// <summary>
/// Resolves the sender, key and revision a send uses. A pinned revision is honoured only when it is the one in
/// force, else the send is refused as <c>configuration_changed</c> without calling the provider. Every failure is
/// fail-closed: no provider call is made with a guessed or half-read pair.
/// </summary>
internal interface IMailSenderResolver
{
    ValueTask<MailSenderResolution> ResolveAsync(Guid? pinnedRevision, CancellationToken cancellationToken);

    /// <summary>Whether a sender could send now or shortly; false makes the request route answer 503.</summary>
    ValueTask<bool> IsConfiguredAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The deployment pair: the configured sender with the key in the secret store. It has no published revision, so a
/// mail pinned to a published revision is refused rather than sent under this pair.
/// </summary>
internal sealed class DeploymentMailSenderResolver(
    IOptions<NotificationOptions> options, ISecretProvider secrets, IHostEnvironment environment)
    : IMailSenderResolver
{
    internal const string NotConfigured = "provider_not_configured";
    internal const string ConfigurationChanged = "configuration_changed";

    public async ValueTask<MailSenderResolution> ResolveAsync(
        Guid? pinnedRevision, CancellationToken cancellationToken)
    {
        if (pinnedRevision is not null)
        {
            return MailSenderResolution.Refused(ConfigurationChanged, permanent: true);
        }

        var from = options.Value.From?.Trim();
        if (string.IsNullOrEmpty(from) || ResendEmailSender.ContainsControlOrSeparator(from))
        {
            return MailSenderResolution.Refused(NotConfigured);
        }

        var key = await ReadKeyAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(key) || !ResendEmailSender.IsVisibleAscii(key))
        {
            return MailSenderResolution.Refused(NotConfigured);
        }

        return MailSenderResolution.Ready(new MailSenderBinding(from, key, RevisionId: null));
    }

    public async ValueTask<bool> IsConfiguredAsync(CancellationToken cancellationToken) =>
        environment.IsDevelopment()
        || !string.IsNullOrWhiteSpace(await ReadKeyAsync(cancellationToken).ConfigureAwait(false));

    private async ValueTask<string?> ReadKeyAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await secrets.GetSecretAsync(SecretNames.ResendApiKey, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }
}

/// <summary>
/// The live pair: one fresh read of the <c>mail.provider</c> group decides whether the published secret, whose
/// fields and key then both come from that same revision, or the deployment pair applies. A group that cannot be
/// read, or a secret that cannot be opened, refuses the send instead of falling back.
/// </summary>
internal sealed class PlatformMailSenderResolver(
    IPlatformSettings settings, DeploymentMailSenderResolver deployment) : IMailSenderResolver
{
    public async ValueTask<MailSenderResolution> ResolveAsync(
        Guid? pinnedRevision, CancellationToken cancellationToken)
    {
        var snapshot = await settings
            .RequireFreshAsync(MailProviderSettings.Group, cancellationToken)
            .ConfigureAwait(false);
        if (snapshot is null)
        {
            return MailSenderResolution.Refused(DeploymentMailSenderResolver.NotConfigured);
        }

        if (pinnedRevision is not null && pinnedRevision != snapshot.RevisionId)
        {
            return MailSenderResolution.Refused(DeploymentMailSenderResolver.ConfigurationChanged, permanent: true);
        }

        if (snapshot.SecretVersion(MailProviderSettings.ApiKeySlot) is null)
        {
            // The stored fields are inert until a key is published: the deployment pair is in force under this
            // revision, so a mail pinned to it is sent under the seed.
            return await deployment.ResolveAsync(null, cancellationToken).ConfigureAwait(false);
        }

        var key = await settings
            .ReadSecretAsync(snapshot, MailProviderSettings.ApiKeySlot, cancellationToken)
            .ConfigureAwait(false);
        var from = snapshot.GetString(MailProviderSettings.SenderField);
        if (key is null
            || !ResendEmailSender.IsVisibleAscii(key)
            || !NotificationValidation.IsValidSender(from)
            || ResendEmailSender.ContainsControlOrSeparator(from))
        {
            return MailSenderResolution.Refused(DeploymentMailSenderResolver.NotConfigured);
        }

        return MailSenderResolution.Ready(new MailSenderBinding(from.Trim(), key, snapshot.RevisionId));
    }

    public async ValueTask<bool> IsConfiguredAsync(CancellationToken cancellationToken)
    {
        var snapshot = await settings.CurrentAsync(MailProviderSettings.Group, cancellationToken).ConfigureAwait(false);

        // A group that cannot be read refuses every send, so it is not configured, whatever the deployment holds.
        if (snapshot is null)
        {
            return false;
        }

        return snapshot.SecretVersion(MailProviderSettings.ApiKeySlot) is not null
            || await deployment.IsConfiguredAsync(cancellationToken).ConfigureAwait(false);
    }
}
