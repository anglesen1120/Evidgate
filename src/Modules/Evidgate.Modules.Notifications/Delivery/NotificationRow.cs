using System.Text.Json;

namespace Evidgate.Modules.Notifications.Delivery;

/// <summary>The states the table's CHECK allows and the guard holds.</summary>
internal static class NotificationStates
{
    internal const string Pending = "pending";

    internal const string Sending = "sending";

    internal const string Sent = "sent";

    internal const string Failed = "failed";

    internal const string DeadLetter = "dead_letter";

    internal const string Suppressed = "suppressed";

    internal static bool IsTerminal(string state) => state is Sent or Failed or DeadLetter or Suppressed;
}

/// <summary>One locked <c>notification</c> row. Params stay JSON text here so no caller mutates the stored shape.</summary>
internal sealed record NotificationRow(
    Guid Id,
    Guid OrgId,
    string NotificationKey,
    string Template,
    string Locale,
    string? RecipientEmail,
    string ParamsJson,
    string State,
    long Attempts,
    string? ProviderMessageId,
    string? LastErrorCode,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt)
{
    internal IReadOnlyDictionary<string, string> Parameters()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        using var document = JsonDocument.Parse(string.IsNullOrEmpty(ParamsJson) ? "{}" : ParamsJson);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (var property in document.RootElement.EnumerateObject())
        {
            var value = property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString() ?? string.Empty,
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => property.Value.GetRawText(),
                _ => string.Empty,
            };
            result[property.Name] = value;
        }

        return result;
    }
}
