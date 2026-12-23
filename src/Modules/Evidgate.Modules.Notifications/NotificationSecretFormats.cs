namespace Evidgate.Modules.Notifications;

/// <summary>Reads the two base64 secrets; null means unset or unusable, and every caller refuses on null.</summary>
internal static class NotificationSecretFormats
{
    internal const int MinPepperBytes = 32;

    private const int MinWebhookKeyBytes = 16;

    private const string WebhookPrefix = "whsec_";

    internal static byte[]? Pepper(string? value) => Decode(value, MinPepperBytes);

    internal static byte[]? WebhookKey(string? value) =>
        value is not null && value.StartsWith(WebhookPrefix, StringComparison.Ordinal)
            ? Decode(value[WebhookPrefix.Length..], MinWebhookKeyBytes)
            : null;

    private static byte[]? Decode(string? base64, int minBytes)
    {
        if (string.IsNullOrWhiteSpace(base64))
        {
            return null;
        }

        var buffer = new byte[base64.Length];
        return Convert.TryFromBase64String(base64, buffer, out var written) && written >= minBytes
            ? buffer[..written]
            : null;
    }
}
