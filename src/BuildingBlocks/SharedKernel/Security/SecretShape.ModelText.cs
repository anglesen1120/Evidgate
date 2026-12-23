using System.Collections.Frozen;
using System.Text;
using System.Text.RegularExpressions;

namespace Evidgate.BuildingBlocks.SharedKernel.Security;

public static partial class SecretShape
{
    // What follows a label when guidance names a scheme or an encoding and not a value.
    private static readonly FrozenSet<string> SchemeNames = new[]
    {
        "oauth2", "oauth2.0", "base64", "base64url", "sha256", "sha-256", "sha384", "sha-384", "sha512", "sha-512",
        "hmac-sha256", "hmac-sha512", "pbkdf2", "argon2id",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    // What separates the pieces of one word: a credential glued to a path, a host or a dotted vendor name.
    private static readonly char[] ModelPieceBreaks = ['/', '\\', '.'];

    // What wraps or punctuates a word without being part of its value.
    private static readonly char[] ModelWordEdges = ['"', '\'', '(', ')', '[', ']', '<', '>', ',', ';', ':', '`', '!', '?', '*', '~', '.'];

    /// <summary>
    /// True when free text about to be saved as a platform instruction, a reason or a run note carries a secret. The prose
    /// rule finds a credential in a sentence; model-facing text also carries a labelled credential
    /// (<c>password:hunter2</c>, <c>Mật khẩu: Hunter2!2024</c>), a hex or random run glued on by a dot or slash, a dotted
    /// vendor token, and a word-shaped value after <c>Bearer</c>, which this rule closes. Ordinary guidance about
    /// passwords, tokens and ids is not a secret.
    /// </summary>
    /// <param name="text">The text, normalised or not.</param>
    public static bool ModelTextLooksSecret(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (ProseLooksSecret(text))
        {
            return true;
        }

        var normalised = text.IsNormalized(NormalizationForm.FormC) ? text : text.Normalize(NormalizationForm.FormC);
        return LabelledCredentialIn(normalised) || GluedPartLooksSecret(normalised) || BearerWordLooksSecret(normalised);
    }

    private static bool LabelledCredentialIn(string text)
    {
        try
        {
            foreach (Match match in LabelledCredential().Matches(text))
            {
                if (ChosenValueLength(match.Groups[1].ValueSpan) > 0)
                {
                    return true;
                }
            }

            return false;
        }
        catch (RegexMatchTimeoutException)
        {
            SecretShapeMetrics.RecordTimeout(SecretPattern.RandomRun);
            return true;
        }
    }

    /// <summary>
    /// The length of the credential at the start of <paramref name="value"/>, the text a label introduces, without the
    /// punctuation that ends a sentence; 0 when the value is ordinary guidance such as "required".
    /// </summary>
    public static int ChosenValueLength(ReadOnlySpan<char> value)
    {
        var trimmed = value.TrimEnd("\"'`.,;:!?)…");
        return LooksLikeChosenValue(trimmed) ? trimmed.Length : 0;
    }

    // A value somebody typed as a password or key mixes letters and digits; "required" or "8" does not.
    private static bool LooksLikeChosenValue(ReadOnlySpan<char> value) =>
        value.Length >= 6
        && value.ContainsAnyInRange('0', '9')
        && (value.ContainsAnyInRange('a', 'z') || value.ContainsAnyInRange('A', 'Z'))
        && !IsPlaceholder(value)
        && !SchemeNames.Contains(value.ToString());

    private static bool GluedPartLooksSecret(string text)
    {
        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = word.Trim(ModelWordEdges);
            if (!trimmed.ContainsAny(ModelPieceBreaks) || trimmed.Contains("://", StringComparison.Ordinal))
            {
                continue;
            }

            var previous = default(ReadOnlySpan<char>);
            foreach (var part in trimmed.Split(ModelPieceBreaks, StringSplitOptions.RemoveEmptyEntries))
            {
                var piece = part.AsSpan().Trim("_-");
                if (piece.Length >= 24 && !IsLabelledDigest(piece, previous) && PieceLooksGenerated(piece))
                {
                    return true;
                }

                previous = piece;
            }

            // A dotted vendor token reads as a run only with the separators taken out; fewer than two dots stay prose,
            // and so does a dotted identifier that reads as words.
            var dotted = trimmed.Replace(".", string.Empty, StringComparison.Ordinal);
            if (dotted.Length >= 24
                && trimmed.Length - dotted.Length >= 2
                && HasLongDottedParts(trimmed)
                && !IsCompound(trimmed)
                && PieceLooksGenerated(dotted))
            {
                return true;
            }
        }

        return false;
    }

    // Dotted pieces of a vendor token are long; a version or a dated name has short parts.
    private static bool HasLongDottedParts(string trimmed)
    {
        foreach (var part in trimmed.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Length < 4)
            {
                return false;
            }
        }

        return true;
    }

    private static bool PieceLooksGenerated(ReadOnlySpan<char> piece)
    {
        var running = SecretPattern.Jwt;
        try
        {
            return LooksGenerated(piece.ToString(), ProseMatch, ref running);
        }
        catch (RegexMatchTimeoutException)
        {
            SecretShapeMetrics.RecordTimeout(running);
            return true;
        }
    }

    // Mid-sentence "Bearer <word>": the next word, when it mixes letters and digits, is a credential rather than prose.
    private static bool BearerWordLooksSecret(string text)
    {
        var armed = false;
        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var value = word.Trim(ModelWordEdges);
            if (armed)
            {
                armed = false;
                if (LooksLikeChosenValue(value))
                {
                    return true;
                }
            }

            armed = value.Equals("Bearer", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    // Vietnamese "password", "passcode" and "secret key", with or without their marks, composed or decomposed.
    private const string VietnameseCredentialLabels =
        @"\b(?:m[aâạậ]\p{Mn}*t\s*(?:kh[aâảẩ]\p{Mn}*u|m[aã]\p{Mn}*)|kh[oó]\p{Mn}*[aá]\p{Mn}*\s*b[ií]\p{Mn}*\s*m[aâạậ]\p{Mn}*t)";

    // The separator after a label and, as group 1, the value.
    private const string LabelledValue = """[\s"“'`*_]*[:=][\s"“'`*_]*([^\s"”“'`]+)""";

    /// <summary>A Vietnamese credential label and its value; group 1 is the value, for <see cref="ChosenValueLength"/>.</summary>
    public const string VietnameseLabelledCredentialPattern = VietnameseCredentialLabels + LabelledValue;

    // A label and its value, optionally spaced: "password: hunter2", "api key=abc123", "Mật khẩu: Hunter2!2024". The
    // English labels also end a compound name ("db_password", "authToken"); the Vietnamese ones start a word.
    [GeneratedRegex(
        @"(?:password|passwd|pwd|passcode|secret|token|api[\s_-]*key|" + VietnameseCredentialLabels + ")" + LabelledValue,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 100)]
    private static partial Regex LabelledCredential();
}
