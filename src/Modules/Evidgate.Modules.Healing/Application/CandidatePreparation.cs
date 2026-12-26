using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Domain;

namespace Evidgate.Modules.Healing.Application;

/// <summary>The checks generation makes twice: before anything has an effect, and again where it writes.</summary>
internal static class CandidateGate
{
    /// <summary>How many candidates of one incident may be waiting at once.</summary>
    public const int LiveCap = 3;

    /// <summary>False while the switch that governs the project is off or cannot be answered.</summary>
    public static async ValueTask<bool> SwitchAllowsAsync(
        IHealingAvailabilityResolver availability, Guid projectId, CancellationToken cancellationToken) =>
        await availability.ResolveAsync(projectId, cancellationToken).ConfigureAwait(false)
            is not (HealingAvailability.Disabled or HealingAvailability.Unavailable);

    /// <summary>Why the current label does not allow a candidate, or null when it does.</summary>
    public static string? LabelStop(CandidateIncident incident)
    {
        if (incident.Label != IncidentLabels.TestDrift)
        {
            return CandidateStop.LabelNotTestDrift;
        }

        // A label given before the context was stored never saw it. An unknown capture time cannot show that.
        return incident.ContextCapturedAt is { } captured && incident.LabelCreatedAt < captured
            ? CandidateStop.LabelOlderThanContext
            : null;
    }
}

/// <summary>One proposal that is not stored yet, with its patch file and the hash an approval would bind to.</summary>
internal sealed record CandidateDraft(LocatorProposal Proposal, string Hash, byte[] Patch);

/// <summary>Everything generation decides from, read before the page outline.</summary>
/// <param name="ContextHash">The incident's captured context.</param>
/// <param name="BaseRevision">The approved script revision the run pins.</param>
/// <param name="BaseContentHash">That revision's content hash.</param>
/// <param name="StepNo">The one step whose locator failed.</param>
/// <param name="Old">That step's locator.</param>
/// <param name="Action">The failed action or matcher, or null.</param>
/// <param name="EarlierTestIds">Test ids the step used in earlier approved revisions.</param>
/// <param name="RetrievalRefs">Earlier similar incidents; they are kept with a candidate and allow nothing.</param>
/// <param name="ExistingHashes">The hashes the incident already has, of any state.</param>
/// <param name="Room">How many more live candidates the incident can take.</param>
internal sealed record CandidateBasis(
    string ContextHash,
    Guid BaseRevision,
    string BaseContentHash,
    int StepNo,
    PatchLocator Old,
    string? Action,
    IReadOnlyList<string> EarlierTestIds,
    IReadOnlyList<Guid> RetrievalRefs,
    IReadOnlySet<string> ExistingHashes,
    int Room)
{
    /// <summary>The proposals worth a file: unknown to the incident, best first, no more than there is room for.</summary>
    public IReadOnlyList<CandidateDraft> Drafts(IReadOnlyList<LocatorProposal> proposals)
    {
        var seen = new HashSet<string>(ExistingHashes, StringComparer.Ordinal);
        var drafts = new List<CandidateDraft>(Room);
        foreach (var proposal in proposals)
        {
            if (drafts.Count == Room)
            {
                break;
            }

            var patch = new HealingPatch(BaseRevision, BaseContentHash, StepNo, Old, proposal.New);
            var hash = patch.CandidateHash(ContextHash, LocatorRules.Version);
            if (seen.Add(hash))
            {
                drafts.Add(new CandidateDraft(proposal, hash, patch.ToCanonicalUtf8()));
            }
        }

        return drafts;
    }
}

/// <summary>The read phase of generation, on the caller's short tenant scope.</summary>
internal sealed class CandidatePreparer(
    IHealingAvailabilityResolver availability,
    IIncidentContextGate context,
    ICandidateWriteStore store,
    IAuthoringRepairBaseReader bases,
    IRetrievalQuery retrieval)
{
    private const int RetrievalRefLimit = 10;

    /// <summary>The basis, or the reason there can be no candidate; nothing is written either way.</summary>
    public async ValueTask<(CandidateBasis? Basis, string? Stop)> PrepareAsync(
        Guid projectId, Guid incidentId, CancellationToken cancellationToken)
    {
        if (!await CandidateGate.SwitchAllowsAsync(availability, projectId, cancellationToken).ConfigureAwait(false))
        {
            return (null, CandidateStop.HealingDisabled);
        }

        if (!await context.UsableAsync(projectId, incidentId, cancellationToken).ConfigureAwait(false))
        {
            return (null, CandidateStop.ContextNotReady);
        }

        var incident = await store.ReadIncidentAsync(projectId, incidentId, cancellationToken).ConfigureAwait(false);
        if (incident?.ContentHash is not { } contextHash)
        {
            return (null, CandidateStop.ContextNotReady);
        }

        return CandidateGate.LabelStop(incident) is { } labelStop
            ? (null, labelStop)
            : await FromScriptAsync(projectId, incidentId, incident, contextHash, cancellationToken)
                .ConfigureAwait(false);
    }

    private async ValueTask<(CandidateBasis? Basis, string? Stop)> FromScriptAsync(
        Guid projectId,
        Guid incidentId,
        CandidateIncident incident,
        string contextHash,
        CancellationToken cancellationToken)
    {
        var repair = await bases.FindAsync(projectId, incident.RunId, incident.CaseId, cancellationToken)
            .ConfigureAwait(false);
        if (repair is null)
        {
            return (null, CandidateStop.NoBaseScript);
        }

        if (incident.LocatorStrategy is null || incident.OldLocator is null)
        {
            return (null, CandidateStop.NoLocator);
        }

        // Two steps with the same locator leave no way to tell which one failed.
        var steps = repair.Steps.Where(bound => Failed(bound, incident)).Take(2).ToArray();
        if (steps.Length != 1)
        {
            return (null, CandidateStop.OldLocatorNotInScript);
        }

        var ledger = await store.LedgerAsync(incidentId, cancellationToken).ConfigureAwait(false);
        var room = CandidateGate.LiveCap - ledger.Count(row => row.Live);
        if (room <= 0)
        {
            return (null, CandidateStop.CandidateCap);
        }

        var earlier = await retrieval.FindAsync(projectId, incidentId, RetrievalRefLimit, cancellationToken)
            .ConfigureAwait(false);
        var step = steps[0];
        var basis = new CandidateBasis(
            contextHash,
            repair.RevisionId,
            repair.ContentHash,
            step.StepNo,
            LocatorOf(step),
            incident.LocatorAction,
            [.. repair.EarlierTestIds.Where(id => id.StepNo == step.StepNo).Select(id => id.Value)],
            [.. earlier.Select(found => found.IncidentId)],
            ledger.Select(row => row.CandidateHash).ToHashSet(StringComparer.Ordinal),
            room);
        return (basis, null);
    }

    private static bool Failed(AuthoringStepLocator step, CandidateIncident incident) =>
        string.Equals(step.Strategy, incident.LocatorStrategy, StringComparison.Ordinal)
        && string.Equals(step.Value, incident.OldLocator, StringComparison.Ordinal)
        && string.Equals(step.Name, incident.OldLocatorName, StringComparison.Ordinal);

    // The script emitter writes `exact: true` for the three strategies that match text.
    private static PatchLocator LocatorOf(AuthoringStepLocator step) => step.Strategy switch
    {
        "role" => new PatchLocator(step.Strategy, step.Value, step.Name, Value: null, Exact: true),
        "label" or "text" => new PatchLocator(step.Strategy, Role: null, Name: null, step.Value, Exact: true),
        _ => new PatchLocator(step.Strategy, Role: null, Name: null, step.Value, Exact: false),
    };
}
