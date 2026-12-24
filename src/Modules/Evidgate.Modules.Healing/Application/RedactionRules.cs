using System.Text.RegularExpressions;
using Evidgate.BuildingBlocks.Observability.Redaction;
using Evidgate.BuildingBlocks.SharedKernel.Security;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// The versioned rule catalogue of the egress redaction pipeline. Credentials, cookies, bearer headers and token shapes
/// come from <see cref="SecretRedactor"/> (the one list of secret-shaped text the log path already uses); the classes a
/// log never needed — personal data, typed input and Vietnamese credential labels — are added here. Masking is a fixed
/// marker per rule, so the same text always masks to the same bytes.
/// </summary>
internal static class RedactionRules
{
    /// <summary>
    /// Changes whenever a rule is added, removed or changed, so a stored report says which catalogue produced it.
    /// </summary>
    internal const string Version = "evg-redact-v5";

    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(250);

    private static readonly SecretRedactor Secrets = new();

    // Quoted spans are single-line and atomic. A backslash before a quote outside a span is consumed as one unit
    // (Escaped), so a run of \' pairs can never open a span: a span that fails to close can then fail only once per
    // quote kind and line, not again from every later candidate start. A call argument may hold brackets nested up to
    // three deep and may wrap over lines; deeper nesting is not matched (known limit).
    private const string Escaped = @"\\['""`\\]";
    private const string Quoted = @"'(?>(?:\\.|[^'\\\r\n]|\\)*)'|""(?>(?:\\.|[^""\\\r\n]|\\)*)""|`(?>(?:\\.|[^`\\\r\n]|\\)*)`";
    private const string Group1 = @"[(\[](?>(?:" + Escaped + "|" + Quoted + @"|[^()\[\]'""`])*)[)\]]";
    private const string Group2 = @"[(\[](?>(?:" + Escaped + "|" + Quoted + "|" + Group1 + @"|[^()\[\]'""`])*)[)\]]";
    private const string Group3 = @"[(\[](?>(?:" + Escaped + "|" + Quoted + "|" + Group2 + @"|[^()\[\]'""`])*)[)\]]";

    // The selector argument of a fill-style call: a literal or an expression such as SEL.a or sel('a,b').
    private const string Selector = @"(?>(?:" + Escaped + "|" + Quoted + "|" + Group3 + @"|[^,()\[\]'""`])+)";

    // What follows a literal value up to the end of its argument ('a' + 'b', 'a' + x). A stray quote is consumed as text.
    private const string ArgumentTail = @"(?>(?:" + Escaped + "|" + Quoted + "|" + Group3 + @"|[^,()\[\]'""`]|['""`])*)";

    // The same for an object member, which also ends at the closing brace. It only follows the value when an operator
    // or another literal does, so the whitespace before a closing brace or bracket is kept.
    private const string MemberTail = @"(?:(?=\s*[-+.*/%?:&|'""`\\])(?>(?:" + Escaped + "|" + Quoted + "|" + Group3 + @"|[^,()\[\]{}'""`]|['""`])*))?";

    // A value literal that is not exactly the generated marker followed by the end of its argument. An unclosed quote
    // ends at the line end (a template literal at the end of the window) and is masked. A Python string prefix
    // (f, r, b, u and the two-letter pairs) belongs to the literal.
    private const string ArgumentEnd = @"(?=\s*(?:[,)]|\z))";
    private const string MemberEnd = @"(?=\s*(?:[,)}\]]|\z))";
    private const string Marker = @"\[redacted:input_value\]";
    private const string StringPrefix = @"(?:fr|rf|br|rb|ur|ru|[fbru])?";
    private const string ValueLiteral =
        StringPrefix + @"'(?!" + Marker + "'" + ArgumentEnd + @")(?>(?:\\.|[^'\\\r\n]|\\)*)(?:'|(?=[\r\n]|\z))"
        + "|" + StringPrefix + @"[@$]{0,2}""(?!" + Marker + @"""" + ArgumentEnd + @")(?>(?:\\.|[^""\\\r\n]|\\)*)(?:""|(?=[\r\n]|\z))"
        + @"|`(?!" + Marker + "`" + ArgumentEnd + @")(?>(?:\\.|[^`\\]|\\)*)(?:`|\z)";

    // The value of an object-literal or JSON member, in either quote kind. A quote that never closes runs to the end
    // of the window: a string may wrap over lines, and masking too much is safer than leaving a line of the value.
    private const string MemberSingle = @"'(?!" + Marker + "'" + MemberEnd + @")(?>(?:\\.|[^'\\]|\\)*)(?:'|\z)";
    private const string MemberDouble = @"""(?!" + Marker + @"""" + MemberEnd + @")(?>(?:\\.|[^""\\]|\\)*)(?:""|\z)";
    private const string MemberTemplate = @"`(?!" + Marker + "`" + MemberEnd + @")(?>(?:\\.|[^`\\]|\\)*)(?:`|\z)";

    // Calls whose first literal argument may be the typed text (the selector, when there is one, comes first).
    private const string TypeCall = @"\.(?:fill|type|pressSequentially|press_sequentially)(?:Async)?\(";

    // Calls whose first argument is always the typed text.
    private const string KeysCall = @"\.(?:sendKeys|send_keys|setValue)\(";

    // No rule uses the non-backtracking engine: an instance of it that has once matched a long span can answer wrong
    // later (dotnet/runtime#138791). Every rule carries a match timeout, and a timeout masks the whole window.
    // private_key, api_key_shape, bearer_token and email are written so that backtracking stays linear; the
    // worst-case corpus test holds them to it.
    // An input value is left alone only when it is exactly the generated marker (an unquoted one also needs a closing
    // delimiter after it: whitespace, > or />); any other text, including a marker prefix, a marker followed by a tail
    // or a different marker, is masked. Names are matched without case; a two-argument call is masked before
    // the one-argument form so the selector of fill('#sel', 'x') is never taken for the value.
    // A private key is masked up to its END line; with none, up to the closing quote of the string it sits in, or the
    // end of the window. Text after a closing quote is out of reach, so a surviving END line is refused by pass two.
    // The key runs first; it would take the names the assignment pass finds values by. A key with no END line can
    // take the call or attribute name an input value is found by (fill(, value=) too, so a header beside any typed
    // input masks the whole window.
    private static readonly Rule[] Catalogue =
    [
        new("private_key", @"-----BEGIN [A-Z ]*PRIVATE KEY(?: BLOCK)?-----(?:[^""'`]*?-----END [A-Z ]*PRIVATE KEY(?: BLOCK)?-----|[^""'`]*)", Prefilter: "PRIVATE KEY"),
        new("api_key_shape", @"\b(?:(?:AKIA|ASIA)[0-9A-Z]{16}|sk-[A-Za-z0-9_\-]{20,}|xox[baprs]-[A-Za-z0-9\-]{10,}|AIza[0-9A-Za-z_\-]{35})"),
        new("bearer_token", @"\bbearer\s+[A-Za-z0-9._~+/=\-]{8,}", Replacement: "Bearer [redacted:bearer_token]", Prefilter: "earer"),
        // A signed address's signature is the credential, and a relative link has no scheme to be recognised by.
        // A numeric entity belongs to the signature unless it encodes a character that ends one.
        new("signed_url", @"((?:[?&]|&amp;)(?:sig|signature|x-amz-signature|x-goog-signature)=)(?!\[redacted:signed_url\](?:&(?!(?:amp;)?#)|[#\s""'<>]|\z))(?:(?!&(?:amp;)?#(?:0*(?:9|1[0-3]|3[24589]|6[02])|x0*(?:9|[a-d]|2[02367]|3[ce]));)&(?:amp;)?#x?[0-9a-f]+;|[^&#\s""'<>])+", Replacement: "$1[redacted:signed_url]", Prefilter: "sig"),
        new("email", @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(?:\.[A-Za-z0-9\-]+)+", Prefilter: "@"),
        new("labelled_credential", SecretShape.VietnameseLabelledCredentialPattern, ChosenValuesOnly: true),
        new("phone", @"(?<!\d)(?:\+84|0)[\s.\-]?[2-9](?:[\s.\-]?\d){8,9}(?!\d)", KeepsRecordIds: true),
        new("phone", @"(?<![\w+])\+\d[\d\s.\-()]{8,16}\d"),
        new("input_value", @"(\bvalue\s*=\s*)""(?!\[redacted:input_value\]"")[^""]*""", Replacement: "$1\"[redacted:input_value]\"", Prefilter: "value"),
        new("input_value", @"(\bvalue\s*=\s*)'(?!\[redacted:input_value\]')[^']*'", Replacement: "$1'[redacted:input_value]'", Prefilter: "value"),
        new("input_value", @"(\bvalue\s*=\s*)(?![""'\s]|\[redacted:input_value\](?:\s|/?>|\z))[^\s""'<>`=]+", Replacement: "$1\"[redacted:input_value]\"", Prefilter: "value"),
        new("input_value", @"(""value""\s*:\s*)(?:" + MemberDouble + ")" + MemberTail, Replacement: "$1\"[redacted:input_value]\"", Prefilter: "\"value\""),
        new("input_value", @"([{,]\s*(?:value|'value'|""value"")\s*:\s*)(?:" + MemberSingle + "|" + MemberDouble + "|" + MemberTemplate + ")" + MemberTail, Replacement: "$1\"[redacted:input_value]\"", Prefilter: "value"),
        new("input_value", "(" + TypeCall + @"(?>\s*)" + Selector + @"\s*,\s*)(?:" + ValueLiteral + ")" + ArgumentTail, Replacement: "$1\"[redacted:input_value]\"", Prefilter: "("),
        new("input_value", "(" + TypeCall + @"(?>\s*))(?:" + ValueLiteral + ")" + ArgumentTail + @"(?=\s*(?:[)(\[]|\z|,(?>\s*)(?!['""`])))", Replacement: "$1\"[redacted:input_value]\"", Prefilter: "("),
        new("input_value", "(" + KeysCall + @"(?>\s*))(?:" + ValueLiteral + ")" + ArgumentTail, Replacement: "$1\"[redacted:input_value]\"", Prefilter: "("),
    ];

    private const string BeginMark = "-----BEGIN";

    // The letters of a header's two words, read with every other character skipped, so no separator, invisible
    // character or line break between the words hides one.
    private const string HeaderWords = "PRIVATEKEY";

    // A BEGIN line is masked above; an END line or a PGP block label that survives means a key was cut from its start.
    private static readonly Regex ResidualPrivateKey = new(
        @"-----END [A-Z ]*PRIVATE KEY|PRIVATE KEY BLOCK",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        MatchTimeout);

    // A BEGIN line as the assignment pass can take it, with room for a key kind or label that CountHeaders does not
    // read (digits, underscores, a name and its separator). The key rule's own marker is not a header.
    private static readonly Regex KeyHeader = new(
        @"-----BEGIN[^\r\n]{0,40}?PRIVATE(?!_key\])[^\r\n]{0,8}?KEY",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        MatchTimeout);

    // One text that reaches the match code of every compiled rule above. Secret shapes are built from fragments so
    // no scanner reads a credential here.
    private const string WarmUpText =
        "+84 912 345 678 +1 202 555 0123\n"
        + "value=\"a\" value='a' value=a {\"value\":\"a\"} {value:'a'}\n"
        + "x.fill('a', 'b') x.fill('b') x.sendKeys('b')\n"
        + "/f?sig=a\n"
        + "a@b.cd Bearer abcdefgh AKIA" + "0000000000000000\n"
        + "mật khẩu: abc123\n"
        + "-----BEGIN PRIVATE " + "KEY-----a-----END PRIVATE " + "KEY-----";

    // A compiled matcher is JIT-compiled by its first match, and that time counts against the match timeout: on a
    // loaded host the first match of a rule can time out and mask a window that holds nothing. Matching once here
    // spends it at type initialisation instead; the result is discarded.
    static RedactionRules()
    {
        var discarded = new Dictionary<string, int>();
        _ = Apply(WarmUpText, discarded);

        // The text above can end Apply before the rule loop, so every rule is matched on its own as well.
        foreach (var rule in Catalogue)
        {
            _ = rule.Apply(WarmUpText, discarded);
        }

        _ = HasResidualPrivateKey(WarmUpText);
    }

    /// <summary>
    /// True when <paramref name="text"/> still holds the header, END line or label of a private key block, or the check
    /// timed out. Pass one masks every header it can, so one left standing heads a key it could not mask.
    /// </summary>
    internal static bool HasResidualPrivateKey(string text)
    {
        try
        {
            return (text.Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase) && ResidualPrivateKey.IsMatch(text))
                || CountHeaders(text) > 0
                || CountKeyHeaders(text) > 0;
        }
        catch (RegexMatchTimeoutException)
        {
            return true;
        }
    }

    /// <summary>True when a key header shows in <paramref name="joined"/> that neither part shows, so the cut between them parts it.</summary>
    internal static bool PartsKeyHeader(string joined, string left, string right) =>
        CountHeaders(joined) > CountHeaders(left) + CountHeaders(right)
        || KeyHeadersParted(CountKeyHeaders(joined), CountKeyHeaders(left), CountKeyHeaders(right));

    // A part whose count timed out is unknown, not large: comparing sums would read it as holding every header.
    internal static bool KeyHeadersParted(int joined, int left, int right) =>
        left == TimedOutCount || right == TimedOutCount || joined > (long)left + right;

    /// <summary>Masks <paramref name="text"/> with every rule and counts the replacements per rule id.</summary>
    /// <param name="text">One window of the payload.</param>
    /// <param name="counts">Receives the replacements per rule id.</param>
    internal static string Apply(string text, Dictionary<string, int> counts)
    {
        var marks = CountMarks(text);
        var headers = CountHeaders(text);
        var keyHeaders = CountKeyHeaders(text);
        var masked = Secrets.RedactTextCounted(text, counts, int.MaxValue);

        // An assignment is masked to the end of its line. Where any pass takes a key header, a key with no END line can
        // no longer be found, so nothing of the text is let through. Running private_key first is no answer: it would
        // take the names the assignment pass finds values by.
        if (LosesKeyHeader() || ((marks > 0 || headers > 0) && InputValueWouldChange(text)))
        {
            return MaskAll(counts);
        }

        foreach (var rule in Catalogue)
        {
            var previous = masked;
            masked = rule.Apply(masked, counts);
            if (rule.Id == "private_key")
            {
                // The blocks it masked are accounted for, so later rules are judged against what is left.
                marks = CountMarks(masked);
                headers = CountHeaders(masked);
                keyHeaders = CountKeyHeaders(masked);
            }
            else if (!string.Equals(previous, masked, StringComparison.Ordinal) && LosesKeyHeader())
            {
                return MaskAll(counts);
            }
        }

        return masked;

        bool LosesKeyHeader() =>
            CountMarks(masked) < marks || CountHeaders(masked) < headers || CountKeyHeaders(masked) < keyHeaders;
    }

    // A count that times out reads as more headers than any result can account for.
    private const int TimedOutCount = int.MaxValue;

    private static int CountKeyHeaders(string text)
    {
        if (!text.Contains("PRIVATE", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        try
        {
            return KeyHeader.Count(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return TimedOutCount;
        }
    }

    private static bool InputValueWouldChange(string text)
    {
        var discard = new Dictionary<string, int>();
        foreach (var rule in Catalogue)
        {
            if (rule.Id == "input_value" && !string.Equals(rule.Apply(text, discard), text, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string MaskAll(Dictionary<string, int> counts)
    {
        counts["private_key"] = counts.GetValueOrDefault("private_key") + 1;
        return "[redacted:private_key]";
    }

    // A literal BEGIN mark counts as a header whatever follows it (a certificate or public key under an assignment is
    // over-masked, which is safe); CountHeaders finds a PRIVATE KEY whose BEGIN mark is disguised.
    private static int CountMarks(string text)
    {
        var count = 0;
        var rest = text.AsSpan();
        int at;
        while ((at = rest.IndexOf(BeginMark, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            count++;
            rest = rest[(at + BeginMark.Length)..];
        }

        return count;
    }

    // A dashed run of at least five, BEGIN, up to twelve letters of key kind, then PRIVATE KEY, read over ASCII letters
    // and dashes only so filler or invisible characters between the parts do not hide a header.
    private static int CountHeaders(string text)
    {
        var scan = new HeaderScan();
        var count = 0;
        foreach (var c in text)
        {
            count += scan.Feed(c);
        }

        return count;
    }

    private static int MatchLetter(char upper, int matched, string word) =>
        upper == word[matched] ? matched + 1 : upper == word[0] ? 1 : 0;

    private struct HeaderScan
    {
        private int _dashes;
        private int _begin;
        private int _letters;
        private int _priv;
        private bool _kind;

        public int Feed(char c)
        {
            if (c == '-')
            {
                if (_kind)
                {
                    _kind = false;
                    _priv = 0;
                }

                _begin = 0;
                _dashes++;
                return 0;
            }

            if (!char.IsAsciiLetter(c))
            {
                if (c == '_' || char.IsAsciiDigit(c))
                {
                    Reset();
                }

                return 0;
            }

            var upper = char.ToUpperInvariant(c);
            if (_kind)
            {
                return FeedKind(upper);
            }

            if (_dashes >= 5 || _begin > 0)
            {
                _begin = MatchLetter(upper, _begin, "BEGIN");
                if (_begin == "BEGIN".Length)
                {
                    _kind = true;
                    _begin = 0;
                    _letters = 0;
                    _priv = 0;
                }
            }
            else
            {
                _begin = 0;
            }

            _dashes = 0;
            return 0;
        }

        private int FeedKind(char upper)
        {
            _dashes = 0;
            if (++_letters > 22)
            {
                Reset();
                return 0;
            }

            _priv = MatchLetter(upper, _priv, HeaderWords);
            if (_priv != HeaderWords.Length)
            {
                return 0;
            }

            Reset();
            return 1;
        }

        private void Reset()
        {
            _kind = false;
            _begin = 0;
            _dashes = 0;
            _letters = 0;
            _priv = 0;
        }
    }

    // ChosenValuesOnly: group 1 is masked only when it reads as a chosen value, so policy prose stays readable.
    // KeepsRecordIds: a match wholly inside a canonical UUID is digits of a record id the answer has to echo.
    private sealed record Rule(
        string Id,
        string Pattern,
        string? Replacement = null,
        string? Prefilter = null,
        bool ChosenValuesOnly = false,
        bool KeepsRecordIds = false)
    {
        private const int UuidLength = 36;

        private static readonly Regex Uuid = new(
            @"\G\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            MatchTimeout);

        private readonly Regex _regex = new(
            Pattern,
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            MatchTimeout);

        private readonly string _marker = Replacement ?? $"[redacted:{Id}]";

        internal string Apply(string text, Dictionary<string, int> counts)
        {
            if (Prefilter is not null && !text.Contains(Prefilter, StringComparison.OrdinalIgnoreCase))
            {
                return text;
            }

            try
            {
                var matches = 0;
                var result = _regex.Replace(text, match =>
                {
                    if (ChosenValuesOnly)
                    {
                        var value = match.Groups[1];
                        var length = SecretShape.ChosenValueLength(value.ValueSpan);
                        if (length == 0)
                        {
                            return match.Value;
                        }

                        matches++;
                        var start = value.Index - match.Index;
                        return string.Concat(
                            match.Value.AsSpan(0, start), _marker, match.Value.AsSpan(start + length));
                    }

                    if (KeepsRecordIds && IsInsideUuid(text, match))
                    {
                        return match.Value;
                    }

                    matches++;
                    return match.Result(_marker);
                });
                if (matches > 0)
                {
                    counts[Id] = counts.GetValueOrDefault(Id) + matches;
                }

                return result;
            }
            catch (RegexMatchTimeoutException)
            {
                counts["regex_timeout"] = counts.GetValueOrDefault("regex_timeout") + 1;
                return "[redacted:regex_timeout]";
            }
        }

        private static bool IsInsideUuid(string text, Match match)
        {
            // Only a UUID starting this far back at most can hold the whole match; \G keeps each try in place.
            for (var start = Math.Max(0, match.Index + match.Length - UuidLength); start <= match.Index; start++)
            {
                if (Uuid.IsMatch(text, start))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
