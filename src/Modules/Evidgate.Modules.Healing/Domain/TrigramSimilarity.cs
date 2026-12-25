namespace Evidgate.Modules.Healing.Domain;

/// <summary>
/// Character-trigram Jaccard similarity of an incident's locator and error text, 0 to 1. The subject's sets are built
/// once; scoring a candidate reuses the scratch set and buffer, so up to 250 candidates of 8 KiB text allocate nothing
/// per candidate beyond the set's retained slots.
/// </summary>
internal sealed class TrigramSimilarity
{
    private const int MinLength = 3;

    private readonly long[] _locator;
    private readonly long[] _error;
    private readonly HashSet<long> _scratch = [];
    private readonly bool _usesLocator;
    private readonly bool _usesError;
    private char[] _buffer = new char[64];

    private TrigramSimilarity(long[] locator, long[] error, bool usesLocator, bool usesError)
    {
        _locator = locator;
        _error = error;
        _usesLocator = usesLocator;
        _usesError = usesError;
    }

    /// <summary>Builds the subject profile from the locator and error text it has; empty values are absent.</summary>
    public static TrigramSimilarity ForSubject(string? oldLocator, string? errorText)
    {
        var builder = new TrigramSimilarity([], [], false, false);
        var locator = builder.Set(builder.Normalize(oldLocator));
        var error = builder.Set(builder.Normalize(errorText));
        return new TrigramSimilarity(locator, error, locator.Length > 0, error.Length > 0);
    }

    /// <summary>
    /// Mean Jaccard over the fields the subject has. A candidate lacking a field the subject has scores 0 for it; a
    /// subject with neither field has similarity 0.
    /// </summary>
    public double Score(string? oldLocator, string? errorText)
    {
        var fields = 0;
        var sum = 0d;
        if (_usesLocator)
        {
            fields++;
            sum += Jaccard(_locator, oldLocator);
        }

        if (_usesError)
        {
            fields++;
            sum += Jaccard(_error, errorText);
        }

        return fields == 0 ? 0d : Math.Clamp(sum / fields, 0d, 1d);
    }

    private double Jaccard(long[] subject, string? text)
    {
        var length = Normalize(text);
        if (length == 0)
        {
            return 0d;
        }

        while (length < MinLength)
        {
            Append(' ', ref length);
        }

        _scratch.Clear();
        Fill(length, _scratch);
        if (_scratch.Count == 0 || subject.Length == 0)
        {
            return 0d;
        }

        var shared = 0;
        foreach (var trigram in subject)
        {
            if (_scratch.Contains(trigram))
            {
                shared++;
            }
        }

        var union = subject.Length + _scratch.Count - shared;
        return union == 0 ? 0d : (double)shared / union;
    }

    /// <summary>Lower-cases, collapses whitespace runs to one space and trims; returns the normalised length.</summary>
    private int Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        var length = 0;
        var pendingSpace = false;
        foreach (var raw in text)
        {
            var ch = char.ToLowerInvariant(raw);
            if (char.IsWhiteSpace(ch))
            {
                pendingSpace = length > 0;
                continue;
            }

            if (pendingSpace)
            {
                Append(' ', ref length);
                pendingSpace = false;
            }

            Append(ch, ref length);
        }

        return length;
    }

    private void Append(char ch, ref int length)
    {
        if (length == _buffer.Length)
        {
            Array.Resize(ref _buffer, _buffer.Length * 2);
        }

        _buffer[length++] = ch;
    }

    private long[] Set(int length)
    {
        if (length == 0)
        {
            return [];
        }

        while (length < MinLength)
        {
            Append(' ', ref length);
        }

        _scratch.Clear();
        Fill(length, _scratch);
        var trigrams = _scratch.ToArray();
        Array.Sort(trigrams);
        _scratch.Clear();
        return trigrams;
    }

    /// <summary>One trigram per window of the normalised text, packed into one long so no string is allocated.</summary>
    private void Fill(int length, HashSet<long> into)
    {
        for (var i = 0; i + MinLength <= length; i++)
        {
            var packed = ((long)_buffer[i] << 32) | ((long)_buffer[i + 1] << 16) | _buffer[i + 2];
            into.Add(packed);
        }
    }
}
