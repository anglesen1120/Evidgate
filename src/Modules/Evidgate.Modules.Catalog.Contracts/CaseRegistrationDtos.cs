using System.Text;

namespace Evidgate.Modules.Catalog.Contracts;

/// <summary>What a CI job pushes (<c>POST /v1/projects/{p}/case-registrations</c>): the whole test tree of one commit.</summary>
/// <param name="CommitSha">The producer-declared commit, 7-64 lower-case hex characters.</param>
/// <param name="Files">Every annotated test file and sidecar of the tree; each path once.</param>
/// <param name="SuitesManifest">Text of <c>evidgate.suites.yaml</c>, or null when the push declares no suite.</param>
public sealed record RegisterCasesRequest(string? CommitSha, IReadOnlyList<RegisterCasesFile>? Files, string? SuitesManifest = null)
{
    // The record text must never carry customer source into a log or an exception.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Files = ").Append(Files?.Count ?? 0);
        return true;
    }
}

/// <summary>One file of the pushed tree.</summary>
/// <param name="Path">Repository-relative path, forward slashes.</param>
/// <param name="Content">The file text.</param>
public sealed record RegisterCasesFile(string? Path, string? Content)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Length = ").Append(Content?.Length ?? 0);
        return true;
    }
}

/// <summary>What the registration did.</summary>
/// <param name="Cases">The per-file case report.</param>
/// <param name="Suites">One row per suite of the manifest, in manifest order.</param>
public sealed record CaseRegistrationReport(CaseSyncReport Cases, IReadOnlyList<RegisteredSuite> Suites);

/// <summary>One suite of the manifest after the push.</summary>
/// <param name="Slug">The manifest's slug.</param>
/// <param name="SuiteId">The suite.</param>
/// <param name="SuiteRevisionId">The revision that holds the pushed members.</param>
/// <param name="RevisionNo">Its number.</param>
/// <param name="Result">One of <see cref="RegisteredSuiteResults"/>.</param>
/// <param name="Warnings">Non-blocking observations.</param>
public sealed record RegisteredSuite(
    string Slug,
    Guid SuiteId,
    Guid SuiteRevisionId,
    int RevisionNo,
    string Result,
    IReadOnlyList<string> Warnings);

/// <summary>The values of <see cref="RegisteredSuite.Result"/>.</summary>
public static class RegisteredSuiteResults
{
    /// <summary>The suite did not exist.</summary>
    public const string Created = "created";

    /// <summary>The suite existed and its head revision changed.</summary>
    public const string Updated = "updated";

    /// <summary>Nothing was written for the suite.</summary>
    public const string Unchanged = "unchanged";
}
