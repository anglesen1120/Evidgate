using System.Buffers;
using System.Text.RegularExpressions;

namespace Evidgate.BuildingBlocks.SharedKernel.Security;

/// <summary>What prose judgement reads around a piece: what a digest is labelled, what follows a scheme, what is a compound.</summary>
public static partial class SecretShape
{
    private static readonly SearchValues<char> HexDigits = SearchValues.Create("0123456789abcdefABCDEF");

    private static readonly SearchValues<char> CompoundBreaks = SearchValues.Create("-/_.");

    private static readonly Func<SecretPattern, string, bool> ProseMatch = static (pattern, text) =>
        (pattern != SecretPattern.RandomRun || !IsCompound(text)) && GeneratedMatch(pattern, text);

    // An id or a route inside a URL is not a key: only prefixes, JWTs and markers count there.
    private static readonly Func<SecretPattern, string, bool> UrlPieceMatch = static (pattern, text) =>
        pattern is not (SecretPattern.HexRun or SecretPattern.RandomRun) && GeneratedMatch(pattern, text);

    /// <summary>A commit id or content hash that the word before it names as one. An unlabelled hex run stays a key.</summary>
    private static bool IsLabelledDigest(ReadOnlySpan<char> piece, ReadOnlySpan<char> label)
    {
        var fits = Is(label, "commit") || Is(label, "sha")
            ? piece.Length is 40 or 64
            : (Is(label, "sha1") && piece.Length == 40)
                || (Is(label, "sha256") && piece.Length == 64)
                || (Is(label, "sha512") && piece.Length == 128);

        return fits && !piece.ContainsAnyExcept(HexDigits);
    }

    private static bool Is(ReadOnlySpan<char> word, string expected) => word.Equals(expected, StringComparison.OrdinalIgnoreCase);

    private static void Arm(ReadOnlySpan<char> piece, bool startsLine, ref ProseScan scan)
    {
        var scheme = Is(piece, "Bearer") ? ProseScheme.Bearer : Is(piece, "Basic") ? ProseScheme.Basic : ProseScheme.None;
        if (scheme == ProseScheme.None)
        {
            return;
        }

        scan.Armed = scheme;
        scan.AfterHeader = Is(scan.Previous, "Authorization") || Is(scan.Previous, "Proxy-Authorization");
        scan.HeaderShaped = scan.AfterHeader || startsLine;
    }

    /// <summary>
    /// Whether the word after <c>Bearer</c>/<c>Basic</c> is its credential. After an authorization header anything but a
    /// plain word is; in a sentence it takes 16 characters that do not read as words, or a <c>Bearer</c> line of its own.
    /// </summary>
    private static bool CredentialLooksSecret(
        ReadOnlySpan<char> credential, ProseScheme scheme, bool endsLine, in ProseScan scan)
    {
        if (scan.AfterHeader)
        {
            return (credential.Length >= 4 && !AllSegments(credential, PlainSegment()))
                || (credential.Length >= 16 && endsLine);
        }

        return credential.Length >= 16
            && (!AllSegments(credential, NaturalSegment())
                || (scheme == ProseScheme.Bearer && scan.HeaderShaped && endsLine));
    }

    /// <summary>
    /// A path, a slug or a branch name: two or more segments that each read as a word or a short number, with at most one
    /// abbreviated commit id, and a full one only right after a <c>commit</c> segment.
    /// </summary>
    private static bool IsCompound(string text)
    {
        var span = text.AsSpan();
        var segments = 0;
        var shortIds = 0;
        var previous = ReadOnlySpan<char>.Empty;
        foreach (var range in span.SplitAny(CompoundBreaks))
        {
            var segment = span[range];
            if (segment.IsEmpty)
            {
                continue;
            }

            if (!Matches(NaturalSegment(), segment))
            {
                var hex = !segment.ContainsAnyExcept(HexDigits);
                var shortId = hex && segment.Length is >= 7 and <= 12 && ++shortIds == 1;
                if (!shortId && !(hex && segment.Length is 40 or 64 && Is(previous, "commit")))
                {
                    return false;
                }
            }

            segments++;
            previous = segment;
        }

        return segments >= 2;
    }

    private static bool AllSegments(ReadOnlySpan<char> text, Regex shape)
    {
        foreach (var range in text.SplitAny(CompoundBreaks))
        {
            var segment = text[range];
            if (!segment.IsEmpty && !Matches(shape, segment))
            {
                return false;
            }
        }

        return true;
    }

    // A segment the shape check could not finish is not a word: the caller then refuses.
    private static bool Matches(Regex shape, ReadOnlySpan<char> segment)
    {
        try
        {
            return segment.Length <= 30 && shape.IsMatch(segment);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    // A word (camel humps allowed) with a short number, a number with a unit, or a numeronym such as i18n.
    [GeneratedRegex(@"\A(?:(?:\p{Lu}?[\p{Ll}\p{M}]+|\p{Lu}+)(?:\p{Lu}[\p{Ll}\p{M}]+)*\d{0,4}|\d{1,4}\p{L}{0,3}|\p{L}\d{1,2}\p{L})\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex NaturalSegment();

    // The same without camel humps: what may follow an authorization header and still be prose.
    [GeneratedRegex(@"\A(?:(?:\p{Lu}?[\p{Ll}\p{M}]+|\p{Lu}+)\d{0,4}|\d{1,4}\p{L}{0,3}|\p{L}\d{1,2}\p{L})\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex PlainSegment();

    private enum ProseScheme
    {
        None,
        Bearer,
        Basic,
    }

    private readonly ref struct ProseWord(ReadOnlySpan<char> raw, bool startsLine, bool endsLine)
    {
        public ReadOnlySpan<char> Raw { get; } = raw;

        public bool StartsLine { get; } = startsLine;

        public bool EndsLine { get; } = endsLine;
    }

    private ref struct ProseScan
    {
        public ReadOnlySpan<char> Previous;
        public ProseScheme Armed;
        public bool AfterHeader;
        public bool HeaderShaped;
    }
}
