using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Notifications.Email;

/// <summary>
/// The rules of the mail provider group: the provider is the one this build sends through, the sender is well made
/// and on an allowed domain, and the provider has shown it can send for that domain with the key. It runs before
/// anything is staged, with no transaction or lock open, and never retries. Every refusal carries a fixed reason.
/// </summary>
internal sealed class MailProviderCheck(
    IPlatformSettings settings, ResendDomainProbe probe, IOptions<NotificationOptions> options)
{
    internal const string Required = "required";
    internal const string Invalid = "invalid";
    internal const string DomainNotAllowed = "domain_not_allowed";
    internal const string InvalidCredential = "invalid_credential";
    internal const string SendOnlyKey = "send_only_key";
    internal const string UnverifiedSender = "unverified_sender";
    internal const string NotVerified = "not_verified";
    internal const string TimedOut = "validation_timeout";

    private const string SecretPath = "/secrets/" + MailProviderSettings.ApiKeySlot;
    private const string ProviderPath = "/fields/" + MailProviderSettings.ProviderField;
    private const string SenderPath = "/fields/" + MailProviderSettings.SenderField;

    internal async ValueTask<Error?> CheckAsync(PlatformSettingsCandidate candidate, CancellationToken cancellationToken)
    {
        if (!string.Equals(
                candidate.Proposed.GetProperty(MailProviderSettings.ProviderField).GetString(),
                MailProviderSettings.Resend,
                StringComparison.Ordinal))
        {
            return Refused(ProviderPath, Invalid);
        }

        var sender = candidate.Proposed.GetProperty(MailProviderSettings.SenderField).GetString() ?? string.Empty;
        if (NotificationValidation.SenderDomain(sender) is not { } domain)
        {
            return Refused(SenderPath, Invalid);
        }

        if (!IsAllowed(domain))
        {
            return Refused(SenderPath, DomainNotAllowed);
        }

        var (key, refusal) = await KeyForProbeAsync(candidate, sender, cancellationToken).ConfigureAwait(false);
        if (refusal is not null)
        {
            return refusal;
        }

        if (key is null)
        {
            return null;
        }

        if (key.Length == 0 || !ResendEmailSender.IsVisibleAscii(key))
        {
            return Refused(SecretPath, InvalidCredential);
        }

        return await probe.ProbeAsync(key, domain, cancellationToken).ConfigureAwait(false) switch
        {
            ResendDomainVerdict.Verified => null,
            ResendDomainVerdict.Unverified => Refused(SenderPath, UnverifiedSender),
            ResendDomainVerdict.SendOnlyKey => Refused(SecretPath, SendOnlyKey),
            ResendDomainVerdict.InvalidCredential => Refused(SecretPath, InvalidCredential),
            ResendDomainVerdict.TimedOut => Refused(SecretPath, TimedOut),
            _ => Refused(SecretPath, NotVerified),
        };
    }

    // The submitted key, else the stored key when the pair changes; null with no refusal when nothing changes.
    private async ValueTask<(string? Key, Error? Refusal)> KeyForProbeAsync(
        PlatformSettingsCandidate candidate, string sender, CancellationToken cancellationToken)
    {
        if (candidate.NewSecret(MailProviderSettings.ApiKeySlot) is { } submitted)
        {
            return (submitted, null);
        }

        var snapshot = await settings.RequireFreshAsync(MailProviderSettings.Group, cancellationToken).ConfigureAwait(false);
        if (snapshot is null)
        {
            return (null, Refused(SecretPath, NotVerified));
        }

        if (snapshot.SecretVersion(MailProviderSettings.ApiKeySlot) is null)
        {
            return (null, Refused(SecretPath, Required));
        }

        var unchanged = string.Equals(
                sender, candidate.Current.GetProperty(MailProviderSettings.SenderField).GetString(), StringComparison.Ordinal)
            && string.Equals(
                candidate.Proposed.GetProperty(MailProviderSettings.ProviderField).GetString(),
                candidate.Current.GetProperty(MailProviderSettings.ProviderField).GetString(),
                StringComparison.Ordinal);
        if (unchanged)
        {
            return (null, null);
        }

        var stored = await settings
            .ReadSecretAsync(snapshot, MailProviderSettings.ApiKeySlot, cancellationToken)
            .ConfigureAwait(false);
        return stored is null ? (null, Refused(SecretPath, NotVerified)) : (stored, null);
    }

    private bool IsAllowed(string domain)
    {
        var allowed = options.Value.AllowedSenderDomains;
        if (string.IsNullOrWhiteSpace(allowed))
        {
            return false;
        }

        foreach (var entry in allowed.Split(','))
        {
            if (string.Equals(entry.Trim(), domain, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static Error Refused(string path, string reason) =>
        Error.Unprocessable(
            "settings_check_failed", "the mail provider settings were not verified", [new ErrorDetail(path, reason)]);
}
