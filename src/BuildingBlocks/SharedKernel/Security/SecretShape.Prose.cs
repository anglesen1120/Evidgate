using System.Buffers;

namespace Evidgate.BuildingBlocks.SharedKernel.Security;

public static partial class SecretShape
{
    private const int LongestProseWord = 4096;

    // Quotes, brackets, sentence punctuation and markdown backticks that wrap a word without being part of it.
    private const string ProseWordEdges = "\"'()[]<>,;`.:";

    // Further wrappers: templates, emphasis, a closing question mark.
    private const string ProseOuterEdges = ProseWordEdges + "?!{}|*~_";

    // What glues a value to a label, a link or a header inside one word.
    private const string PieceBreaks = "=:()[]{}<>|*\"'`,;~!?$&\\#@%";

    // A query or path component of a URL is judged on its own, for prefixes and markers only.
    private const string UrlBreaks = "/?&#@";

    private const string Markup = "*`~";

    // Where a URL ends inside a word: what follows is ordinary text again.
    private static readonly SearchValues<char> UrlTerminators = SearchValues.Create(")]>*|,\"'`");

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
        var inner = Unwrap(word.Raw);
        if (inner.IsEmpty)
        {
            // Punctuation or a fence on its own: a scheme word before it stays armed for the next word.
            scan.InTemplate |= scan.Armed != ProseScheme.None && word.Raw.Contains("{{", StringComparison.Ordinal);
            CloseLabel(word, ref scan);
            return false;
        }

        var armed = scan.Armed;
        scan.Armed = ProseScheme.None;
        if (armed != ProseScheme.None && CredentialLooksSecret(inner, word.Raw, armed, word.EndsLine, scan))
        {
            return true;
        }

        scan.InTemplate = false;
        if (IsLabelledDigestWord(inner))
        {
            CloseLabel(word, ref scan);
            return false;
        }

        var assignment = AssignmentIn(inner);
        if (assignment == ProseAssignment.Valued
            || WholeWordLooksSecret(inner, word.Raw.Trim(ProseWordEdges), scan.DigestLabel)
            || PartsLookSecret(inner, word, ref scan))
        {
            return true;
        }

        // A sentence that ends on Bearer or Basic names it, so only a run of letters and digits after it is a value.
        if (scan.Armed != ProseScheme.None && EndsSentence(word.Raw))
        {
            scan.Armed = scan.Armed is ProseScheme.Bearer or ProseScheme.Basic ? ProseScheme.Token : ProseScheme.None;
        }

        // Only a word left open on "=" takes the next one; a quoted or finished mention of "token=" does not.
        if (assignment == ProseAssignment.Open && !word.EndsLine && word.Raw.TrimEnd("*_~").EndsWith("="))
        {
            scan.Armed = ProseScheme.Assigned;
        }

        CloseLabel(word, ref scan);
        return false;
    }

    // A digest label does not reach into the next sentence or line.
    private static void CloseLabel(ProseWord word, ref ProseScan scan)
    {
        if (word.EndsLine || EndsSentence(word.Raw))
        {
            scan.DigestLabel = default;
        }
    }

    // Both trimmings are judged: the wider one finds a wrapped value, the narrow one keeps a marker's own punctuation.
    private static bool WholeWordLooksSecret(ReadOnlySpan<char> inner, ReadOnlySpan<char> narrow, ReadOnlySpan<char> label) =>
        PieceLooksSecret(inner, label)
        || (narrow.Length != inner.Length && PieceLooksSecret(narrow, label))
        || (inner.ContainsAny(Markup) && PieceLooksSecret(WithoutMarkup(inner), label));

    /// <summary><c>pwd=abc</c> assigns a value however short it is; <c>pwd=</c> alone gives the next word as its value.</summary>
    private static ProseAssignment AssignmentIn(ReadOnlySpan<char> word)
    {
        var plain = word.ContainsAny(Markup) ? WithoutMarkup(word).AsSpan() : word;
        var found = ProseAssignment.None;
        foreach (var marker in AssignmentMarkers)
        {
            var at = plain.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
            {
                continue;
            }

            if (at + marker.Length < plain.Length)
            {
                return ProseAssignment.Valued;
            }

            found = ProseAssignment.Open;
        }

        return found;
    }

    /// <summary>Judges the text of a word and every URL inside it.</summary>
    private static bool PartsLookSecret(ReadOnlySpan<char> inner, ProseWord word, ref ProseScan scan)
    {
        var rest = inner;
        while (rest.IndexOf("://", StringComparison.Ordinal) is var colon and >= 0)
        {
            var after = rest[(colon + 3)..];
            var next = after.IndexOf("://", StringComparison.Ordinal);
            var bounded = next < 0 ? after : after[..next];
            var end = bounded.IndexOfAny(UrlTerminators);
            end = end < 0 ? bounded.Length : end;

            // The scheme stays with the text before it, so a key glued to it is still judged.
            // The userinfo rule reads back into the text before, where the URL before this one left the scheme.
            var offset = inner.Length - rest.Length;
            if (PiecesLookSecret(rest[..colon], ProsePart.Text, word, ref scan, inner.Length)
                || UrlCredentialLooksSecret(inner[..(offset + colon + 3 + bounded.Length)], offset + colon)
                || UrlLooksSecret(after[..end], word, ref scan, inner.Length))
            {
                return true;
            }

            rest = after[end..];
        }

        return PiecesLookSecret(rest, ProsePart.Text, word, ref scan, inner.Length);
    }

    /// <summary>The userinfo rule is anchored on a scheme, so it reads the URL from the scheme's first letter.</summary>
    private static bool UrlCredentialLooksSecret(ReadOnlySpan<char> text, int colon)
    {
        var start = colon;
        while (start > 0 && (char.IsAsciiLetterOrDigit(text[start - 1]) || text[start - 1] is '+' or '.' or '-'))
        {
            start--;
        }

        while (start < colon && !char.IsAsciiLetter(text[start]))
        {
            start++;
        }

        var url = text[start..];
        return url.Length >= 8 && ValueLooksSecret(Capped(url));
    }

    // Userinfo, query and fragment carry values and are judged in full; host and path carry ids and routes.
    private static bool UrlLooksSecret(ReadOnlySpan<char> url, ProseWord word, ref ProseScan scan, int judgedLength)
    {
        var authority = url.IndexOfAny("/?#");
        var at = url[..(authority < 0 ? url.Length : authority)].LastIndexOf('@');
        var query = url.IndexOfAny("?#");
        query = query < 0 ? url.Length : query;

        return PiecesLookSecret(url[..Math.Max(at, 0)], ProsePart.UrlValue, word, ref scan, judgedLength)
            || PiecesLookSecret(url[(at + 1)..Math.Max(query, at + 1)], ProsePart.UrlPath, word, ref scan, judgedLength)
            || PiecesLookSecret(url[query..], ProsePart.UrlValue, word, ref scan, judgedLength);
    }

    /// <summary>Judges the pieces of one part in order; a scheme piece judges the piece glued after it, or arms the next word.</summary>
    private static bool PiecesLookSecret(
        ReadOnlySpan<char> part, ProsePart kind, ProseWord word, ref ProseScan scan, int judgedLength)
    {
        var rest = part;
        var first = true;
        while (NextPiece(ref rest, kind != ProsePart.Text, out var piece))
        {
            var armed = scan.Armed;
            scan.Armed = ProseScheme.None;
            if (armed != ProseScheme.None && CredentialLooksSecret(piece, piece, armed, word.EndsLine, scan))
            {
                return true;
            }

            // The whole word is already judged.
            if ((kind != ProsePart.Text || piece.Length != judgedLength)
                && PieceLooksSecret(piece, scan.DigestLabel, kind == ProsePart.UrlPath))
            {
                return true;
            }

            Arm(piece, first && word.StartsLine, ref scan);
            Remember(piece, ref scan);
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

    private static bool PieceLooksSecret(ReadOnlySpan<char> piece, ReadOnlySpan<char> label, bool urlPath = false) =>
        piece.Length >= 8
        && !IsLabelledDigest(piece, label)
        && (ValueLooksSecret(Capped(piece), urlPath ? UrlPieceMatch : ProseMatch) || SegmentLooksSecret(piece));

    // A token glued after a full stop or a slash: only prefixes, JWTs and markers count for a segment.
    private static bool SegmentLooksSecret(ReadOnlySpan<char> piece)
    {
        foreach (var range in piece.Split('/'))
        {
            var part = piece[range];

            // A JWT holds full stops itself, so it is read from its header to the end of the path part.
            var jwt = part.IndexOf(".eyJ", StringComparison.Ordinal);
            if (IsGluedToken(part, piece.Length) || (jwt >= 0 && IsGluedToken(part[(jwt + 1)..], piece.Length)))
            {
                return true;
            }

            foreach (var word in part.Split('.'))
            {
                if (IsGluedToken(part[word], piece.Length))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsGluedToken(ReadOnlySpan<char> segment, int pieceLength) =>
        segment.Length >= 8 && segment.Length < pieceLength && ValueLooksSecret(Capped(segment), UrlPieceMatch);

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

    private static string Capped(ReadOnlySpan<char> value) =>
        value.Length > LongestProseWord ? value[..LongestProseWord].ToString() : value.ToString();
}
