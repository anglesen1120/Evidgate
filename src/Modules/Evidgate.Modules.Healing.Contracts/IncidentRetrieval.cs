namespace Evidgate.Modules.Healing.Contracts;

/// <summary>
/// Earlier incidents of one project that look like a given one, ranked. Advisory only: a result may order what a
/// reader sees, never decide a permission, an approval, a label or an apply.
/// </summary>
public interface IRetrievalQuery
{
    /// <summary>The most results one call returns.</summary>
    const int MaxK = 20;

    /// <summary>
    /// Up to <paramref name="k"/> captured incidents of <paramref name="projectId"/>, recorded before the subject in
    /// another run, that share its fingerprint or its error class, strongest class first. The organisation is the caller's ambient tenant
    /// scope, never a parameter. A subject that does not exist in that scope or has no captured context gives an empty list.
    /// </summary>
    /// <param name="projectId">The project the subject and every result belong to.</param>
    /// <param name="incidentId">The incident to find earlier look-alikes for.</param>
    /// <param name="k">How many results at most, 1 to <see cref="MaxK"/>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="k"/> is outside 1 to <see cref="MaxK"/>.</exception>
    Task<IReadOnlyList<RetrievedIncident>> FindAsync(
        Guid projectId, Guid incidentId, int k, CancellationToken cancellationToken);
}

/// <summary>How a result matched its subject; the strongest class sorts first and similarity orders only inside a class.</summary>
public enum IncidentRankClass
{
    /// <summary>Same fingerprint, same locator and same locator name.</summary>
    SameLocator = 1,

    /// <summary>Same fingerprint and locator name; the locator is written differently.</summary>
    LocatorDiffers = 2,

    /// <summary>Same fingerprint, another locator name. The fingerprint joins locators that differ only in words a user reads.</summary>
    NameDiffers = 3,

    /// <summary>Same error class only.</summary>
    SameErrorClass = 4,
}

/// <summary>The closed set of codes <see cref="RetrievedIncident.Explanation"/> is made of.</summary>
public static class RetrievalExplanation
{
    /// <summary>The fingerprint and its version are equal.</summary>
    public const string SameFingerprint = "same_fingerprint";

    /// <summary>Both incidents have a locator and it is the same.</summary>
    public const string SameLocator = "same_locator";

    /// <summary>The fingerprint is shared but the locators are not equal.</summary>
    public const string LocatorDiffers = "locator_differs";

    /// <summary>Both incidents have a locator name and it is the same.</summary>
    public const string SameLocatorName = "same_locator_name";

    /// <summary>The fingerprint is shared but the locator names are not equal.</summary>
    public const string NameDiffers = "name_differs";

    /// <summary>The error class is the same.</summary>
    public const string SameErrorClass = "same_error_class";

    /// <summary>The engine is the same; it orders results and never excludes one.</summary>
    public const string SameEngine = "same_engine";
}

/// <summary>One earlier incident and why it was returned. It carries no error text and no file.</summary>
/// <param name="IncidentId">The earlier incident.</param>
/// <param name="RunId">The run it belongs to.</param>
/// <param name="CaseId">The failing test case.</param>
/// <param name="Fingerprint">The fingerprint of the break, or null when nothing identified it.</param>
/// <param name="FingerprintVersion">The version of the fingerprint rules, or null.</param>
/// <param name="ErrorClass">The failure class.</param>
/// <param name="LocatorStrategy">How the failed locator was written, or null.</param>
/// <param name="OldLocator">The masked locator value, or null. Never log it.</param>
/// <param name="OldLocatorName">The masked accessible name, or null. Never log it.</param>
/// <param name="LocatorAction">The action on the locator, or null.</param>
/// <param name="Engine">The framework that ran the case.</param>
/// <param name="Label">The current triage label, or null before triage.</param>
/// <param name="LabelSource"><c>rule</c>, <c>model</c> or <c>human</c> beside a label. A rule label is a hypothesis.</param>
/// <param name="CreatedAt">When the incident was recorded.</param>
/// <param name="RankClass">How the incident matched the subject.</param>
/// <param name="Similarity">Trigram similarity of locator and error text, 0 to 1; orders results inside a class.</param>
/// <param name="Explanation">The <see cref="RetrievalExplanation"/> codes that hold for this result; never empty.</param>
public sealed record RetrievedIncident(
    Guid IncidentId,
    Guid RunId,
    Guid CaseId,
    string? Fingerprint,
    string? FingerprintVersion,
    string ErrorClass,
    string? LocatorStrategy,
    string? OldLocator,
    string? OldLocatorName,
    string? LocatorAction,
    string Engine,
    string? Label,
    string? LabelSource,
    DateTimeOffset CreatedAt,
    IncidentRankClass RankClass,
    double Similarity,
    IReadOnlyList<string> Explanation)
{
    /// <summary>Names the incident and its class only, so locator text never reaches a log line.</summary>
    public override string ToString() => $"RetrievedIncident {{ IncidentId = {IncidentId}, RankClass = {RankClass} }}";
}
