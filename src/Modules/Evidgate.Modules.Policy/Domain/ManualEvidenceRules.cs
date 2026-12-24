using Evidgate.Modules.Authoring.Contracts;

namespace Evidgate.Modules.Policy.Domain;

/// <summary>
/// The manual side of the release rule, pure and deterministic. A frozen revision counts only when it was judged against
/// the release's current component set and is readable; for each required (case, version) the most recently closed
/// eligible revision containing it decides, and nothing that is missing, blocked, skipped or unknown ever reads as a pass.
/// </summary>
internal static class ManualEvidenceRules
{
    /// <summary>The most revisions one aggregation reads.</summary>
    internal const int MaxRevisions = 200;

    /// <summary>The most required cases one aggregation reads.</summary>
    internal const int MaxRequiredCases = 2000;

    internal const string Missing = "manual_evidence_missing";

    internal const string NotPassed = "manual_case_not_passed";

    internal const string NotExecuted = "manual_case_not_executed";

    internal const string ReleaseMismatch = "manual_release_mismatch";

    private const string Pass = "PASS";

    private const string Fail = "FAIL";

    private const string Inconclusive = "INCONCLUSIVE";

    private const string Complete = "complete";

    private const string Incomplete = "incomplete";

    private const string Counted = "counted";

    private const string Superseded = "superseded";

    private const string MismatchStatus = "mismatch";

    private enum Kind
    {
        Eligible,
        Mismatched,
        Unreadable,
    }

    private sealed record Entry(ManualEvidenceRevision Revision, Kind Kind)
    {
        public ManualEvidenceRevision Revision { get; } = Revision;

        public Kind Kind { get; } = Kind;
    }

    private sealed record Outcome(Guid? Winner, string? Code, bool Failed, bool HasStatus)
    {
        public Guid? Winner { get; } = Winner;

        public string? Code { get; } = Code;

        public bool Failed { get; } = Failed;

        public bool HasStatus { get; } = HasStatus;
    }

    private sealed record Verdict(bool Complete, string Decision, SortedSet<string> Reasons)
    {
        public bool Complete { get; } = Complete;

        public string Decision { get; } = Decision;

        public SortedSet<string> Reasons { get; } = Reasons;
    }

    /// <summary>Evaluates the manual evidence of one release; <paramref name="required"/> null means the policy names no selector.</summary>
    internal static ManualAggregate Evaluate(
        string releaseComponentsHash,
        IReadOnlyList<ManualEvidenceRevision> revisions,
        ManualRequiredCases? required,
        string? selectorHash)
    {
        ArgumentNullException.ThrowIfNull(releaseComponentsHash);
        ArgumentNullException.ThrowIfNull(revisions);

        if (required is { Exceeded: true })
        {
            return Exceeded(selectorHash);
        }

        var entries = revisions
            .OrderBy(r => r.ClosedAt)
            .ThenBy(r => r.RevisionId)
            .Select(r => new Entry(r, Classify(r, releaseComponentsHash)))
            .ToList();
        var eligible = entries.Where(e => e.Kind == Kind.Eligible).Select(e => e.Revision).ToList();
        var pins = required is null ? PinLatest(eligible) : ExplicitPins(required);
        if (required is null && pins.Count > MaxRequiredCases)
        {
            return Exceeded(selectorHash);
        }

        var latest = LatestResults(eligible);
        var outcomes = pins.Select(p => Resolve(p, latest)).ToList();
        var selectorResolved = required?.SelectorResolved ?? true;
        var unreadable = entries.Any(e => e.Kind == Kind.Unreadable);
        var verdict = Judge(pins, outcomes, eligible.Count > 0, selectorResolved, unreadable);
        if (entries.Any(e => e.Kind == Kind.Mismatched) && verdict.Decision != Pass)
        {
            verdict.Reasons.Add(ReleaseMismatch);
        }

        var document = new ManualInputsDocument(
            selectorHash, selectorResolved, false, pins, Revisions(entries, outcomes));
        return new ManualAggregate(document, verdict.Complete ? Complete : Incomplete, verdict.Decision, [.. verdict.Reasons]);
    }

    /// <summary>The aggregate of a release with more revisions or required cases than one aggregation reads.</summary>
    internal static ManualAggregate Exceeded(string? selectorHash) =>
        new(
            new ManualInputsDocument(selectorHash, true, true, [], []),
            Incomplete,
            Inconclusive,
            [ReleaseAggregationRules.BoundExceeded]);

    /// <summary>Combines the automated and the manual aggregate of a release whose policy asks for both.</summary>
    internal static ReleaseAggregate Combine(ReleaseAggregate automated, ManualAggregate manual)
    {
        ArgumentNullException.ThrowIfNull(automated);
        ArgumentNullException.ThrowIfNull(manual);

        var decision = automated.Decision == Fail || manual.Decision == Fail
            ? Fail
            : automated.Decision == Pass && manual.Decision == Pass ? Pass : Inconclusive;
        var complete = automated.Completeness == Complete && manual.Completeness == Complete;
        var reasons = new SortedSet<string>(automated.Reasons.Concat(manual.Reasons), StringComparer.Ordinal);

        return new ReleaseAggregate(
            automated.PolicyRevisionId,
            automated.Components,
            complete ? Complete : Incomplete,
            decision,
            [.. reasons]);
    }

    private static Kind Classify(ManualEvidenceRevision revision, string releaseComponentsHash)
    {
        if (!string.Equals(revision.ReleaseComponentsHash, releaseComponentsHash, StringComparison.Ordinal))
        {
            return Kind.Mismatched;
        }

        return revision.Readable ? Kind.Eligible : Kind.Unreadable;
    }

    private static Verdict Judge(
        List<ManualRequiredInput> pins,
        List<Outcome> outcomes,
        bool hasEligible,
        bool selectorResolved,
        bool unreadable)
    {
        var decision = outcomes.Any(o => o.Failed)
            ? Fail
            : pins.Count > 0 && selectorResolved && !unreadable && outcomes.All(o => o.Code is null) ? Pass : Inconclusive;
        var complete = pins.Count > 0 && selectorResolved && !unreadable && outcomes.All(o => o.HasStatus);

        var reasons = new SortedSet<string>(StringComparer.Ordinal);
        if (!hasEligible)
        {
            reasons.Add(Missing);
        }
        else
        {
            // Zero required cases is a gap only once there is evidence to look at; with none, "missing" already says it.
            reasons.UnionWith(outcomes.Where(o => o.Code is not null).Select(o => o.Code!));
            if (pins.Count == 0)
            {
                reasons.Add(NotExecuted);
            }
        }

        if (!selectorResolved || unreadable)
        {
            reasons.Add(NotExecuted);
        }

        return new Verdict(complete, decision, reasons);
    }

    // Without a selector every case of the eligible revisions is required, at the version of the latest one containing it.
    private static List<ManualRequiredInput> PinLatest(IReadOnlyList<ManualEvidenceRevision> eligible)
    {
        var versions = new Dictionary<Guid, Guid>();
        foreach (var revision in eligible)
        {
            foreach (var result in revision.Results)
            {
                versions[result.CaseId] = result.VersionId;
            }
        }

        return [.. versions
            .OrderBy(v => v.Key)
            .Select(v => new ManualRequiredInput(v.Key, v.Value))];
    }

    private static List<ManualRequiredInput> ExplicitPins(ManualRequiredCases required) =>
        [.. required.Cases
            .OrderBy(c => c.CaseId)
            .DistinctBy(c => c.CaseId)
            .Select(c => new ManualRequiredInput(c.CaseId, c.VersionId))];

    // Revisions arrive oldest first, so a later write is the more recently closed one and replaces the earlier.
    private static Dictionary<(Guid CaseId, Guid VersionId), (Guid Revision, string? Status)> LatestResults(
        IReadOnlyList<ManualEvidenceRevision> eligible)
    {
        var latest = new Dictionary<(Guid, Guid), (Guid, string?)>();
        foreach (var revision in eligible)
        {
            foreach (var result in revision.Results)
            {
                latest[(result.CaseId, result.VersionId)] = (revision.RevisionId, result.Status);
            }
        }

        return latest;
    }

    private static Outcome Resolve(
        ManualRequiredInput pin,
        Dictionary<(Guid CaseId, Guid VersionId), (Guid Revision, string? Status)> latest)
    {
        if (pin.VersionId is not { } version || !latest.TryGetValue((pin.CaseId, version), out var hit))
        {
            return new Outcome(null, NotExecuted, false, false);
        }

        return hit.Status switch
        {
            "passed" => new Outcome(hit.Revision, null, false, true),
            "failed" => new Outcome(hit.Revision, NotPassed, true, true),
            null => new Outcome(hit.Revision, NotExecuted, false, false),
            _ => new Outcome(hit.Revision, NotPassed, false, true),
        };
    }

    private static List<ManualRevisionInput> Revisions(
        List<Entry> entries,
        List<Outcome> outcomes)
    {
        var decided = DecidedCodes(outcomes);
        var result = new List<ManualRevisionInput>(entries.Count);
        foreach (var (revision, kind) in entries)
        {
            (string Status, IReadOnlyList<string> Reasons) entry = kind switch
            {
                Kind.Mismatched => (MismatchStatus, [ReleaseMismatch]),
                Kind.Unreadable => (MismatchStatus, [NotExecuted]),
                _ when decided.TryGetValue(revision.RevisionId, out var codes) => (Counted, [.. codes]),
                _ => (Superseded, Array.Empty<string>()),
            };
            result.Add(new ManualRevisionInput(
                revision.ManualRunId, revision.RevisionId, revision.ContentHash, entry.Status, entry.Reasons));
        }

        return result;
    }

    // The codes each revision decides.
    private static Dictionary<Guid, SortedSet<string>> DecidedCodes(List<Outcome> outcomes)
    {
        var decided = new Dictionary<Guid, SortedSet<string>>();
        foreach (var outcome in outcomes)
        {
            if (outcome.Winner is not { } winner)
            {
                continue;
            }

            if (!decided.TryGetValue(winner, out var codes))
            {
                decided[winner] = codes = new SortedSet<string>(StringComparer.Ordinal);
            }

            if (outcome.Code is { } code)
            {
                codes.Add(code);
            }
        }

        return decided;
    }
}
