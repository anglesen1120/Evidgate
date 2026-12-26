using Evidgate.BuildingBlocks.SharedKernel.Results;

namespace Evidgate.Modules.Identity.SignUp;

/// <summary>What a person says they accepted of one document. Untrusted until <see cref="SignUpAcceptance.Check"/>.</summary>
internal sealed record AcceptedDocument(string? Version, string? Sha256, string? Language);

/// <summary>The acceptance carried from the start request to the callback, inside the protected state cookie.</summary>
internal sealed record SignUpAcceptance(AcceptedDocument? Terms, AcceptedDocument? Privacy)
{
    /// <summary>
    /// The refusal of this acceptance against what is released now, or null when both documents are accepted at
    /// their current version, language and hash. An empty acceptance is refused, never vacuously complete.
    /// </summary>
    public Error? Check(IReleasedDocuments released)
    {
        ArgumentNullException.ThrowIfNull(released);

        // Without both documents released there is nothing a person could accept, so the door is shut.
        if (!Has(released, ReleasedDocuments.Terms) || !Has(released, ReleasedDocuments.Privacy))
        {
            return SignUpErrors.Closed;
        }

        if (!IsComplete(Terms) || !IsComplete(Privacy))
        {
            return SignUpErrors.AcceptanceRequired;
        }

        return IsCurrent(released, ReleasedDocuments.Terms, Terms!)
            && IsCurrent(released, ReleasedDocuments.Privacy, Privacy!)
                ? null
                : SignUpErrors.AcceptanceOutdated;
    }

    private static bool Has(IReleasedDocuments released, string document) =>
        released.Documents.Any(entry => entry.Document == document);

    private static bool IsComplete(AcceptedDocument? accepted) =>
        accepted is
        {
            Version.Length: > 0,
            Sha256.Length: > 0,
            Language.Length: > 0,
        };

    private static bool IsCurrent(IReleasedDocuments released, string document, AcceptedDocument accepted) =>
        released.Documents.Any(entry =>
            entry.Document == document
            && entry.Language == accepted.Language
            && entry.Version == accepted.Version
            && entry.Sha256 == accepted.Sha256);
}
