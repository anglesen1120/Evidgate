namespace Evidgate.Modules.Authoring.Contracts;

/// <summary>The locator one step of a script binds. The texts are stored script text and are not to be logged.</summary>
/// <param name="StepNo">The step number.</param>
/// <param name="Strategy"><c>role</c>, <c>label</c>, <c>testid</c>, <c>text</c> or <c>css</c>.</param>
/// <param name="Value">The lookup value; for <c>role</c> the ARIA role.</param>
/// <param name="Name">The accessible name of a role locator, otherwise null.</param>
public sealed record AuthoringStepLocator(int StepNo, string Strategy, string Value, string? Name)
{
    /// <inheritdoc />
    public override string ToString() => $"{nameof(AuthoringStepLocator)} {StepNo} {Strategy}";
}

/// <summary>A test id a step used in an earlier approved revision of the same manual case and case version.</summary>
public sealed record AuthoringEarlierTestId(int StepNo, string Value);

/// <summary>The approved script revision a locator repair starts from.</summary>
/// <param name="RevisionId">The revision.</param>
/// <param name="ContentHash">Its content hash.</param>
/// <param name="Steps">The bound locators of the script, by step number.</param>
/// <param name="EarlierTestIds">Test ids of earlier approved revisions.</param>
public sealed record AuthoringRepairBase(
    Guid RevisionId,
    string ContentHash,
    IReadOnlyList<AuthoringStepLocator> Steps,
    IReadOnlyList<AuthoringEarlierTestId> EarlierTestIds);

/// <summary>Reads what a run executed for one catalogue case.</summary>
public interface IAuthoringRepairBaseReader
{
    /// <summary>
    /// The approved revision the run pins for the case, read on the caller's tenant scope. Null when the run pins no
    /// revision for it, or more than one, so no base is ever guessed.
    /// </summary>
    ValueTask<AuthoringRepairBase?> FindAsync(
        Guid projectId, Guid runId, Guid caseId, CancellationToken cancellationToken);
}
