using System.Text;

namespace Evidgate.Modules.Healing.Domain;

/// <summary>
/// Normalises a CSS or XPath locator for fingerprint <c>fp1</c>: dynamic parts of ids, classes and attribute values
/// are replaced and the touching attribute selectors of a compound are sorted, while tags, combinators and positions
/// stay. A value this reader cannot follow is used as written, because dropping part of it could join two breaks.
/// </summary>
internal static class IncidentSelectorText
{
    private const int MaxHexEscape = 6;

    internal static string Css(string selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        return new CssReader(selector).Read() ?? selector;
    }

    internal static string XPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return QuotedLiterals(path) ?? path;
    }

    /// <summary>
    /// The length of the CSS escape at <paramref name="at"/>. A hex escape of a letter or digit also answers that
    /// character, because <c>CSS.escape</c> writes a leading digit as <c>\31 </c>.
    /// </summary>
    private static int Escape(string text, int at, out char decoded)
    {
        var end = at + 1;
        var code = 0;
        while (end < text.Length && end - at <= MaxHexEscape && char.IsAsciiHexDigit(text[end]))
        {
            code = (code * 16) + Uri.FromHex(text[end++]);
        }

        decoded = '\0';
        if (end == at + 1)
        {
            return Math.Min(2, text.Length - at);
        }

        if (end < text.Length && text[end] == ' ')
        {
            end++;
        }

        if (code < 128 && char.IsAsciiLetterOrDigit((char)code))
        {
            decoded = (char)code;
        }

        return end - at;
    }

    /// <summary>A name or attribute value with its escaped letters and digits read; other escapes stay.</summary>
    private static string Decode(string text)
    {
        if (!text.Contains('\\', StringComparison.Ordinal))
        {
            return text;
        }

        var output = new StringBuilder(text.Length);
        for (var at = 0; at < text.Length;)
        {
            if (text[at] != '\\')
            {
                output.Append(text[at++]);
                continue;
            }

            var length = Escape(text, at, out var decoded);
            if (decoded == '\0')
            {
                output.Append(text, at, length);
            }
            else
            {
                output.Append(decoded);
            }

            at += length;
        }

        return output.ToString();
    }

    /// <summary>Dynamic parts replaced inside quoted literals only, or null when a quote never closes.</summary>
    private static string? QuotedLiterals(string path)
    {
        var output = new StringBuilder(path.Length);
        for (var i = 0; i < path.Length; i++)
        {
            var c = path[i];
            output.Append(c);
            if (c is not ('"' or '\''))
            {
                continue;
            }

            var close = path.IndexOf(c, i + 1);
            if (close < 0)
            {
                return null;
            }

            output.Append(IncidentDynamicParts.Replace(path[(i + 1)..close])).Append(c);
            i = close;
        }

        return output.ToString();
    }

    /// <summary>Reads a selector, its <c>&gt;&gt;</c>-separated parts each by their own engine.</summary>
    private sealed class CssReader(string source)
    {
        private readonly StringBuilder _output = new(source.Length);
        private int _at;

        internal string? Read()
        {
            while (_at < source.Length)
            {
                if (!ReadPart())
                {
                    return null;
                }
            }

            return _output.ToString();
        }

        private bool ReadPart()
        {
            while (_at < source.Length && char.IsWhiteSpace(source[_at]))
            {
                _output.Append(source[_at++]);
            }

            var engine = Engine();
            if (engine == "css")
            {
                Copy(engine.Length + 1);
                return ReadCss();
            }

            var xpath = engine == "xpath" || (engine is null && IsBareXPath());
            if (engine is null && !xpath)
            {
                return ReadCss();
            }

            var part = source[_at..PartEnd()];
            var normalised = xpath ? QuotedLiterals(part)
                : engine is "id" or "data-testid" or "data-test-id" or "data-test" ? IncidentDynamicParts.Replace(part)
                : part;
            _output.Append(normalised);
            _at += part.Length;
            CopyChain();
            return normalised is not null;
        }

        private bool ReadCss()
        {
            var depth = 0;
            while (_at < source.Length)
            {
                if (depth == 0 && CopyChain())
                {
                    return true;
                }

                switch (source[_at])
                {
                    case '"' or '\'':
                        var close = ClosingQuote(_at);
                        if (close < 0)
                        {
                            return false;
                        }

                        Copy(close + 1 - _at);
                        break;
                    case '[':
                        if (!ReadAttributes())
                        {
                            return false;
                        }

                        break;
                    case '#' or '.':
                        ReadName();
                        break;
                    case '(':
                        depth++;
                        Copy(1);
                        break;
                    case ')' when depth > 0:
                        depth--;
                        Copy(1);
                        break;
                    case ')' or ']':
                        return false;
                    case '\\':
                        Copy(2);
                        break;
                    default:
                        Copy(1);
                        break;
                }
            }

            return depth == 0;
        }

        private void ReadName()
        {
            Copy(1);
            var start = _at;
            while (_at < source.Length && (source[_at] == '\\' || IsNameChar(source[_at])))
            {
                _at = source[_at] == '\\' ? _at + Escape(source, _at, out _) : _at + 1;
            }

            _output.Append(IncidentDynamicParts.Replace(Decode(source[start.._at])));
        }

        private bool ReadAttributes()
        {
            var blocks = new List<string>();
            while (_at < source.Length && source[_at] == '[')
            {
                var block = ReadAttribute();
                if (block is null)
                {
                    return false;
                }

                blocks.Add(block);
            }

            blocks.Sort(StringComparer.Ordinal);
            foreach (var block in blocks)
            {
                _output.Append(block);
            }

            return true;
        }

        /// <summary>One <c>[name op value flag]</c> block with the value normalised, or null when it never closes.</summary>
        private string? ReadAttribute()
        {
            var start = _at;
            var i = SkipTo(start + 1, "=][\"'");
            if (i >= source.Length || source[i] is not ('=' or ']'))
            {
                return null;
            }

            if (source[i] == ']')
            {
                _at = i + 1;
                return source[start.._at];
            }

            i++;
            while (i < source.Length && char.IsWhiteSpace(source[i]))
            {
                i++;
            }

            var head = source[start..i];
            string value;
            if (i < source.Length && source[i] is '"' or '\'')
            {
                var close = ClosingQuote(i);
                if (close < 0)
                {
                    return null;
                }

                value = source[i] + IncidentDynamicParts.Replace(Decode(source[(i + 1)..close])) + source[close];
                i = close + 1;
            }
            else
            {
                var from = i;
                while (i < source.Length && source[i] != ']' && !char.IsWhiteSpace(source[i]))
                {
                    i = source[i] == '\\' ? i + Escape(source, i, out _) : i + 1;
                }

                value = IncidentDynamicParts.Replace(Decode(source[from..i]));
            }

            var end = SkipTo(i, "][\"'");
            if (end >= source.Length || source[end] != ']')
            {
                return null;
            }

            _at = end + 1;
            return head + value + source[i.._at];
        }

        /// <summary>The engine name of a part written <c>name=…</c>, else null: no CSS selector starts that way.</summary>
        private string? Engine()
        {
            var i = _at;
            while (i < source.Length && (char.IsAsciiLetter(source[i]) || source[i] is '-' or '_' or ':'))
            {
                i++;
            }

            return i > _at && i < source.Length && source[i] == '=' ? source[_at..i] : null;
        }

        private bool IsBareXPath()
        {
            var rest = source.AsSpan(_at);
            return rest.StartsWith("//") || rest.StartsWith("..");
        }

        private int PartEnd()
        {
            var i = _at;
            while (i < source.Length && !source.AsSpan(i).StartsWith(">>"))
            {
                if (source[i] is '"' or '\'')
                {
                    var close = ClosingQuote(i);
                    i = close < 0 ? source.Length : close + 1;
                }
                else
                {
                    i++;
                }
            }

            return i;
        }

        private int ClosingQuote(int open)
        {
            for (var i = open + 1; i < source.Length; i = Next(i))
            {
                if (source[i] == source[open])
                {
                    return i;
                }
            }

            return -1;
        }

        private int SkipTo(int from, string stops)
        {
            var i = from;
            while (i < source.Length && !stops.Contains(source[i], StringComparison.Ordinal))
            {
                i = Next(i);
            }

            return i;
        }

        // A backslash takes the character after it with it.
        private int Next(int i) => Math.Min(source.Length, i + (source[i] == '\\' ? 2 : 1));

        private bool CopyChain()
        {
            if (!source.AsSpan(_at).StartsWith(">>"))
            {
                return false;
            }

            Copy(2);
            return true;
        }

        private void Copy(int count)
        {
            var length = Math.Min(count, source.Length - _at);
            _output.Append(source, _at, length);
            _at += length;
        }

        private static bool IsNameChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' || c >= 0x80;
    }
}
