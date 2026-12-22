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

    private static readonly SearchValues<char> PlaceholderName =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ_-.");

    private static readonly SearchValues<char> ShellName = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZ_");

    // What may close a sentence, a bracket or a JSON string after a placeholder.
    private static readonly SearchValues<char> PlaceholderTail = SearchValues.Create("\"'`,;.:!?)]}*_~");

    /// <summary>A commit id or content hash that the word before it names as one. An unlabelled hex run stays a key.</summary>
    private static bool IsLabelledDigest(ReadOnlySpan<char> piece, ReadOnlySpan<char> label)
    {
        var fits = Is(label, "commit") || Is(label, "sha")
            ? piece.Length is 40 or 64
            : ((Is(label, "sha1") || Is(label, "sha-1")) && piece.Length == 40)
                || ((Is(label, "sha256") || Is(label, "sha-256")) && piece.Length == 64)
                || ((Is(label, "sha512") || Is(label, "sha-512")) && piece.Length == 128);

        return fits && !piece.ContainsAnyExcept(HexDigits);
    }

    /// <summary>The label and the digest written as one word: <c>commit=…</c>, <c>sha256-…</c>.</summary>
    private static bool IsLabelledDigestWord(ReadOnlySpan<char> word)
    {
        var split = word.LastIndexOfAny("=:-");
        if (split <= 0)
        {
            return false;
        }

        // The label is everything before the separator: anything glued in front of it is judged as usual.
        return IsLabelledDigest(word[(split + 1)..], word[..split]);
    }

    private static bool Is(ReadOnlySpan<char> word, string expected) => word.Equals(expected, StringComparison.OrdinalIgnoreCase);

    // "commit id" and "commit hash" still name a commit.
    private static void Remember(ReadOnlySpan<char> piece, ref ProseScan scan)
    {
        scan.Previous = piece;
        if (!((Is(piece, "id") || Is(piece, "hash")) && Is(scan.DigestLabel, "commit")))
        {
            scan.DigestLabel = piece;
        }
    }

    private static void Arm(ReadOnlySpan<char> piece, bool startsLine, ref ProseScan scan)
    {
        var scheme = Is(piece, "Bearer") ? ProseScheme.Bearer
            : Is(piece, "Basic") ? ProseScheme.Basic
            : Is(piece, "token") ? ProseScheme.Token
            : ProseScheme.None;
        if (scheme == ProseScheme.None)
        {
            return;
        }

        scan.Armed = scheme;
        scan.AfterHeader = scheme != ProseScheme.Token
            && (Is(scan.Previous, "Authorization") || Is(scan.Previous, "Proxy-Authorization"));
        scan.HeaderShaped = scan.AfterHeader || startsLine;
    }

    /// <summary>
    /// Whether the word after a scheme word or an open assignment is its credential. A template placeholder never is.
    /// After an authorization header a long word, a word with digits or one that is not a plain word is; in a sentence
    /// it takes letters and digits run together, a Basic <c>user:password</c>, or a long word that does not read as words.
    /// </summary>
    private static bool CredentialLooksSecret(
        ReadOnlySpan<char> credential, ReadOnlySpan<char> raw, ProseScheme scheme, bool endsLine, in ProseScan scan)
    {
        if (IsPlaceholder(raw) || (scan.InTemplate && !credential.ContainsAnyExcept(PlaceholderName)))
        {
            return false;
        }

        if (scheme == ProseScheme.Assigned)
        {
            return true;
        }

        if (scheme == ProseScheme.Token)
        {
            return HasMixedRun(credential);
        }

        var hasDigit = credential.ContainsAnyInRange('0', '9');
        if (scan.AfterHeader)
        {
            return credential.Length >= 16
                || (credential.Length >= 6 && hasDigit)
                || (credential.Length >= 4 && !AllSegments(credential, PlainSegment()));
        }

        if (HasMixedRun(credential) && (scheme == ProseScheme.Bearer || credential.Length >= 16))
        {
            return true;
        }

        // "Basic" is an everyday word, so camel humps may follow it; a Bearer value written that way is a token.
        return (scheme == ProseScheme.Basic && IsUserAndPassword(credential))
            || (credential.Length >= 16
                && (!AllSegments(credential, scheme == ProseScheme.Bearer ? PlainSegment() : NaturalSegment())
                    || (scheme == ProseScheme.Bearer && (hasDigit || (scan.HeaderShaped && endsLine)))));
    }

    /// <summary><c>&lt;token&gt;</c>, <c>{{token}}</c>, <c>${TOKEN}</c> or <c>$TOKEN</c>: a name to fill in, not a value.</summary>
    private static bool IsPlaceholder(ReadOnlySpan<char> raw)
    {
        var word = raw.TrimStart("\"'`(*[");
        var (opening, closing) = word switch
        {
            ['{', '{', ..] => (2, "}}"),
            ['$', '{', ..] => (2, "}"),
            ['{', ..] => (1, "}"),
            ['<', ..] => (1, ">"),
            ['$', ..] => (1, string.Empty),
            _ => (0, string.Empty),
        };
        if (opening == 0)
        {
            return false;
        }

        // A bare $NAME is a shell variable only in capitals; "$uperSecret" is a password.
        var rest = word[opening..];
        var length = closing.Length == 0 ? rest.IndexOfAnyExcept(ShellName) : rest.IndexOf(closing, StringComparison.Ordinal);
        if (length < 0)
        {
            length = closing.Length == 0 ? rest.Length : 0;
        }

        var name = rest[..length];
        return !name.IsEmpty
            && !name.ContainsAnyExcept(PlaceholderName)
            && !rest[(length + closing.Length)..].ContainsAnyExcept(PlaceholderTail);
    }

    // Eight or more characters run together with letters and digits: how keys and passwords are made, not words.
    private static bool HasMixedRun(ReadOnlySpan<char> text)
    {
        foreach (var range in text.SplitAny(CompoundBreaks))
        {
            var segment = text[range];
            if (segment.Length >= 8
                && segment.ContainsAnyInRange('0', '9')
                && (segment.ContainsAnyInRange('a', 'z') || segment.ContainsAnyInRange('A', 'Z')))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsUserAndPassword(ReadOnlySpan<char> credential)
    {
        Span<byte> bytes = stackalloc byte[192];
        if (credential.Length is < 8 or > 256 || !Convert.TryFromBase64Chars(credential, bytes, out var length))
        {
            return false;
        }

        var decoded = bytes[..length];
        return decoded.Contains((byte)':') && !decoded.ContainsAnyExceptInRange((byte)' ', (byte)'~');
    }

    /// <summary>
    /// A path, a slug or a branch name: two or more segments that each read as a word or a short number, with at most one
    /// abbreviated commit id, and a full one only right after a <c>commit</c> segment.
    /// </summary>
    private static bool IsCompound(string text)
    {
        var span = text.AsSpan();
        var tally = default(CompoundTally);
        foreach (var range in span.Split('/'))
        {
            var part = span[range];
            if (part.Length == 36 && Uuid().IsMatch(part))
            {
                tally.Segments++;
                tally.Previous = default;
            }
            else if (!ReadsAsWords(part, ref tally))
            {
                return false;
            }
        }

        return tally.Segments >= 2;
    }

    private static bool ReadsAsWords(ReadOnlySpan<char> part, ref CompoundTally tally)
    {
        foreach (var range in part.SplitAny(CompoundBreaks))
        {
            var segment = part[range];
            if (segment.IsEmpty)
            {
                continue;
            }

            if (!Matches(NaturalSegment(), segment))
            {
                var hex = !segment.ContainsAnyExcept(HexDigits);
                var shortId = hex && segment.Length is >= 7 and <= 12 && ++tally.ShortIds == 1;
                if (!shortId && !(hex && segment.Length is 40 or 64 && Is(tally.Previous, "commit")))
                {
                    return false;
                }
            }

            tally.Segments++;
            tally.Previous = segment;
        }

        return true;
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

    // The same without camel humps: what may follow a Bearer value or an authorization header and still be prose.
    [GeneratedRegex(@"\A(?:(?:\p{Lu}?[\p{Ll}\p{M}]+|\p{Lu}+)\d{0,4}|\d{1,4}\p{L}{0,3}|\p{L}\d{1,2}\p{L})\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex PlainSegment();

    private enum ProseScheme
    {
        None,
        Bearer,
        Basic,
        Token,
        Assigned,
    }

    private enum ProseAssignment
    {
        None,
        Open,
        Valued,
    }

    private enum ProsePart
    {
        Text,
        UrlPath,
        UrlValue,
    }

    private ref struct CompoundTally
    {
        public ReadOnlySpan<char> Previous;
        public int Segments;
        public int ShortIds;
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
        public ReadOnlySpan<char> DigestLabel;
        public ProseScheme Armed;
        public bool InTemplate;
        public bool AfterHeader;
        public bool HeaderShaped;
    }
}
