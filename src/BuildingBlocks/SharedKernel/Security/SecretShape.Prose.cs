namespace Evidgate.BuildingBlocks.SharedKernel.Security;

public static partial class SecretShape
{
    private const int LongestProseWord = 4096;

    // Quotes, brackets, sentence punctuation and markdown backticks that wrap a word without being part of it.
    private const string ProseWordEdges = "\"'()[]<>,;`.:";

    /// <summary>
    /// True when free text (a sentence, a paragraph, a multi-line note) carries a secret. The whole-value rule of
    /// <see cref="ValueLooksSecret(string)"/> treats an ordinary sentence that mentions a "token " as a secret and misses a
    /// credential that sits inside a longer text, so prose is judged word by word: each whitespace-separated word, with
    /// quotes, brackets, backticks and sentence punctuation trimmed from its ends, is tested on its own; a
    /// <c>Bearer</c>/<c>Basic</c> word is tested together with the word after it; private-key armour is tested as a phrase.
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
        var previousWasScheme = false;
        var index = 0;
        while (index < span.Length)
        {
            var word = NextWord(span, ref index);
            if (word.IsEmpty)
            {
                continue;
            }

            if (WordLooksSecret(word, ref previousWasScheme))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The next whitespace-separated word from <paramref name="index"/> on, with one leading separator and punctuation trimmed.</summary>
    private static ReadOnlySpan<char> NextWord(ReadOnlySpan<char> span, ref int index)
    {
        while (index < span.Length && char.IsWhiteSpace(span[index]))
        {
            index++;
        }

        var start = index;
        while (index < span.Length && !char.IsWhiteSpace(span[index]))
        {
            index++;
        }

        return span[start..index].Trim(ProseWordEdges);
    }

    /// <summary>Judges one trimmed word; a scheme word arms the next word, which must then be at least 16 characters long.</summary>
    private static bool WordLooksSecret(ReadOnlySpan<char> word, ref bool previousWasScheme)
    {
        if (previousWasScheme && word.Length >= 16)
        {
            return true;
        }

        previousWasScheme = word.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
            || word.Equals("Basic", StringComparison.OrdinalIgnoreCase);

        return word.Length >= 8
            && ValueLooksSecret(word.Length > LongestProseWord ? word[..LongestProseWord].ToString() : word.ToString());
    }
}
