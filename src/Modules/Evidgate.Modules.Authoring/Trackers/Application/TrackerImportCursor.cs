using System.Text;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>
/// What an import resumes from: the provider's cursor plus the children still waiting for a parent. Without waiting
/// children the provider cursor is handed out unchanged; a wrapped cursor starts with a marker that no provider cursor
/// begins with, and it carries only provider identities, never issue text or credentials.
/// </summary>
/// <param name="ProviderCursor">The provider's own cursor, or null to start from the first page.</param>
/// <param name="Pending">Children waiting for a parent.</param>
internal sealed record TrackerImportCursor(string? ProviderCursor, IReadOnlyList<PendingParent> Pending)
{
    // Not KeysetCursor: that codec holds one (created_at, id) row position. This continuation also carries a provider
    // cursor and waiting children, so it needs its own shape; both bounds stay at the contract's 2048.
    /// <summary>The bound the contract puts on a cursor in both directions.</summary>
    internal const int MaxLength = 2048;

    private const string Marker = "~1|";
    private const char Separator = '|';

    /// <summary>Reads a cursor the caller passed; false only for a wrapped cursor that is malformed.</summary>
    /// <param name="value">The cursor from the request body, or null.</param>
    /// <param name="cursor">The decoded continuation.</param>
    internal static bool TryRead(string? value, out TrackerImportCursor cursor)
    {
        cursor = new TrackerImportCursor(null, []);
        if (value is null)
        {
            return true;
        }

        if (value.Length > MaxLength)
        {
            return false;
        }

        if (!value.StartsWith(Marker, StringComparison.Ordinal))
        {
            cursor = new TrackerImportCursor(value, []);
            return true;
        }

        var parts = value[Marker.Length..].Split(Separator);
        if (!Embeddable(parts[0]))
        {
            return false;
        }

        var pending = new List<PendingParent>();
        var children = new HashSet<string>(StringComparer.Ordinal);
        foreach (var segment in parts[1..])
        {
            var fields = segment.Split(':');
            if (fields.Length != 2 || !SafeId(fields[0]) || !SafeId(fields[1]) || !children.Add(fields[0]))
            {
                return false;
            }

            pending.Add(new PendingParent(fields[0], fields[1]));
        }

        cursor = new TrackerImportCursor(EmptyToNull(parts[0]), pending);
        return true;
    }

    /// <summary>Encodes the continuation for a run that stopped early.</summary>
    /// <remarks>
    /// Returns false when the waiting children do not fit the bound. The caller then stops the run without a
    /// continuation; re-running a narrower import is idempotent.
    /// </remarks>
    /// <param name="providerCursor">The provider cursor to resume the read at.</param>
    /// <param name="pending">Children waiting for a parent.</param>
    /// <param name="continuation">The cursor to hand out; null whenever false is returned.</param>
    internal static bool TryWrite(string? providerCursor, IReadOnlyList<PendingParent> pending, out string? continuation)
    {
        ArgumentNullException.ThrowIfNull(pending);

        // Each source already bounds its own cursor to the contract's length.
        if (pending.Count == 0)
        {
            continuation = providerCursor;
            return true;
        }

        continuation = null;
        if (!Embeddable(providerCursor))
        {
            return false;
        }

        var encoded = new StringBuilder(Marker).Append(providerCursor);
        foreach (var pair in pending)
        {
            var segment = $"{Separator}{pair.ChildProviderId}:{pair.ParentProviderId}";
            if (!SafeId(pair.ChildProviderId) || !SafeId(pair.ParentProviderId) || encoded.Length + segment.Length > MaxLength)
            {
                return false;
            }

            encoded.Append(segment);
        }

        continuation = encoded.ToString();
        return true;
    }

    private static bool Embeddable(string? value) =>
        value is null || (value.Length <= MaxLength && value.All(IsEmbeddableCharacter));

    private static bool IsEmbeddableCharacter(char character) =>
        char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or '+' or '/' or '=';

    private static bool SafeId(string value) =>
        value.Length is > 0 and <= 200 && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');

    private static string? EmptyToNull(string value) => value.Length == 0 ? null : value;
}
