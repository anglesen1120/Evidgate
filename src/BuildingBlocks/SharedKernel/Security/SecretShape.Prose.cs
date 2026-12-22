namespace Evidgate.BuildingBlocks.SharedKernel.Security;

public static partial class SecretShape
{
    private const int LongestProseWord = 4096;

    // Quotes, brackets, sentence punctuation and markdown backticks that wrap a word without being part of it.
    private const string ProseWordEdges = "\"'()[]<>,;`.:";

    // Further wrappers: templates, emphasis, a closing question mark.
    private const string ProseOuterEdges = ProseWordEdges + "?!{}|*~_";

    // What glues a value to a label, a link or a header inside one word.
    private const string PieceBreaks = "=:()[]{}<>|*\"'`,;~!?$&\\";

    // A query or path component of a URL is judged on its own, for prefixes and markers only.
    private const string UrlBreaks = "/?&#@";

    private const string Markup = "*`~";

    /// <summary>
    /// True when free text (a sentence, a paragraph, a multi-line note) carries a secret. The whole-value rule of
    /// <see cref="ValueLooksSecret(string)"/> treats an ordinary sentence that mentions a "token " as a secret and misses a
    /// credential that sits inside a longer text, so prose is judged word by word: each whitespace-separated word without
    /// its wrapping, then each piece of it that a label, link, markdown mark or URL glued on; the word after
    /// <c>Bearer</c>/<c>Basic</c> when it reads like a credential; private-key armour as a phrase. The text is never changed.
    /// </summary>
    /// <param name="text">The text, normalised or not.</param>
    public static bool ProseLooksSecret(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (text.Contains("-----BEGIN ", StringComparison.Ordinal))
        {
            return true;
        }

        var span = text.AsSpan();
        var scan = default(ProseScan);
        var index = 0;
        while (NextWord(span, ref index, out var word))
        {
            if (WordLooksSecret(word, ref scan))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The next whitespace-separated word from <paramref name="index"/> on, with where it stands on its line.</summary>
    private static bool NextWord(ReadOnlySpan<char> span, scoped ref int index, out ProseWord word)
    {
        var startsLine = index == 0;
        while (index < span.Length && char.IsWhiteSpace(span[index]))
        {
            startsLine |= span[index] == '\n';
            index++;
        }

        var start = index;
        while (index < span.Length && !char.IsWhiteSpace(span[index]))
        {
            index++;
        }

        var after = index;
        while (after < span.Length && span[after] != '\n' && char.IsWhiteSpace(span[after]))
        {
            after++;
        }

        word = new ProseWord(span[start..index], startsLine, after == span.Length || span[after] == '\n');
        return !word.Raw.IsEmpty;
    }

    private static bool WordLooksSecret(ProseWord word, ref ProseScan scan)
    {
        var narrow = word.Raw.Trim(ProseWordEdges);
        var inner = Unwrap(word.Raw);
        var armed = scan.Armed;
        scan.Armed = ProseScheme.None;

        if (armed != ProseScheme.None && CredentialLooksSecret(inner, armed, word.EndsLine, scan))
        {
            return true;
        }

        // Both trimmings are judged: the wider one finds a wrapped value, the narrow one keeps a marker's own punctuation.
        if (PieceLooksSecret(inner, scan.Previous)
            || (narrow.Length != inner.Length && PieceLooksSecret(narrow, scan.Previous)))
        {
            return true;
        }

        if (inner.ContainsAny(Markup) && PieceLooksSecret(WithoutMarkup(inner), scan.Previous))
        {
            return true;
        }

        var url = inner.IndexOf("://", StringComparison.Ordinal);
        url = url < 0 ? inner.Length : SchemeStart(inner, url);

        if (PiecesLookSecret(inner[..url], word, ref scan, inner.Length, insideUrl: false)
            || UrlsLookSecret(inner[url..])
            || PiecesLookSecret(inner[url..], word, ref scan, inner.Length, insideUrl: true))
        {
            return true;
        }

        // A sentence that ends on the scheme word names it; nothing after it is its credential.
        if (scan.Armed != ProseScheme.None && EndsSentence(word.Raw))
        {
            scan.Armed = ProseScheme.None;
        }

        return false;
    }

    /// <summary>Judges the pieces of one word in order; a scheme piece judges the piece glued after it, or arms the next word.</summary>
    private static bool PiecesLookSecret(
        ReadOnlySpan<char> part, ProseWord word, ref ProseScan scan, int judgedLength, bool insideUrl)
    {
        var rest = part;
        var first = true;
        while (NextPiece(ref rest, insideUrl, out var piece))
        {
            var armed = scan.Armed;
            scan.Armed = ProseScheme.None;
            if (armed != ProseScheme.None && CredentialLooksSecret(piece, armed, word.EndsLine, scan))
            {
                return true;
            }

            // The whole word is already judged; a URL's pieces are judged by the narrower URL rule.
            if ((insideUrl || piece.Length != judgedLength) && PieceLooksSecret(piece, scan.Previous, insideUrl))
            {
                return true;
            }

            Arm(piece, first && word.StartsLine, ref scan);
            scan.Previous = piece;
            first = false;
        }

        return false;
    }

    private static bool NextPiece(scoped ref ReadOnlySpan<char> rest, bool insideUrl, out ReadOnlySpan<char> piece)
    {
        while (!rest.IsEmpty)
        {
            var end = 0;
            while (end < rest.Length && !IsPieceBreak(rest[end], insideUrl))
            {
                end++;
            }

            piece = rest[..end].Trim("_-.");
            rest = end == rest.Length ? default : rest[(end + 1)..];
            if (!piece.IsEmpty)
            {
                return true;
            }
        }

        piece = default;
        return false;
    }

    private static bool IsPieceBreak(char c, bool insideUrl) => c < 128
        ? PieceBreaks.Contains(c, StringComparison.Ordinal) || (insideUrl && UrlBreaks.Contains(c, StringComparison.Ordinal))
        : IsNonAsciiBreak(c);

    private static bool PieceLooksSecret(ReadOnlySpan<char> piece, ReadOnlySpan<char> previous, bool insideUrl = false) =>
        piece.Length >= 8
        && !IsLabelledDigest(piece, previous)
        && ValueLooksSecret(Capped(piece), insideUrl ? UrlPieceMatch : ProseMatch);

    /// <summary>The word without what wraps it, including curly quotes, ellipses and invisible marks.</summary>
    private static ReadOnlySpan<char> Unwrap(ReadOnlySpan<char> word)
    {
        var start = 0;
        var end = word.Length;
        while (start < end && IsWrapper(word[start]))
        {
            start++;
        }

        while (end > start && IsWrapper(word[end - 1]))
        {
            end--;
        }

        return word[start..end];
    }

    private static bool IsWrapper(char c) =>
        c < 128 ? ProseOuterEdges.Contains(c, StringComparison.Ordinal) : IsNonAsciiBreak(c);

    private static bool IsNonAsciiBreak(char c) =>
        char.IsPunctuation(c) || char.IsSymbol(c) || char.IsSurrogate(c)
        || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format;

    private static string WithoutMarkup(ReadOnlySpan<char> word) =>
        string.Concat(word.ToString().Split(Markup.ToCharArray()));

    private static bool EndsSentence(ReadOnlySpan<char> raw)
    {
        var trimmed = raw.TrimEnd("\"')]}");
        return !trimmed.IsEmpty && trimmed[^1] is '.' or '!' or '?';
    }

    /// <summary>Where the scheme of the <c>://</c> at <paramref name="colon"/> starts.</summary>
    private static int SchemeStart(ReadOnlySpan<char> word, int colon)
    {
        var start = colon;
        while (start > 0 && (char.IsAsciiLetterOrDigit(word[start - 1]) || word[start - 1] is '+' or '.' or '-'))
        {
            start--;
        }

        return start;
    }

    /// <summary>Judges every URL of the word from its scheme on, where the userinfo rule is anchored.</summary>
    private static bool UrlsLookSecret(ReadOnlySpan<char> word)
    {
        var index = 0;
        while (word[index..].IndexOf("://", StringComparison.Ordinal) is var colon and >= 0)
        {
            var url = word[SchemeStart(word, index + colon)..];
            if (url.Length >= 8 && ValueLooksSecret(Capped(url)))
            {
                return true;
            }

            index += colon + 3;
        }

        return false;
    }

    private static string Capped(ReadOnlySpan<char> value) =>
        value.Length > LongestProseWord ? value[..LongestProseWord].ToString() : value.ToString();
}
