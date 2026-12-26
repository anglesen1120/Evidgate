using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Domain;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Healing.Application;

/// <summary>A draft whose patch file is already in storage and not yet recorded.</summary>
internal sealed record StoredCandidate(CandidateDraft Draft, StoredPatchFile File);

/// <summary>The strategies of the candidates one generation wrote, and why it stopped early, if it did.</summary>
internal sealed record CandidateMintResult(IReadOnlyList<string> Strategies, string? Stop);

/// <summary>
/// The write phase of generation, inside one tenant transaction: the incident row is locked, the switch, the label
/// and the cap are checked again, and every candidate is written with its patch artifact, its event and its audit
/// row. A file that ends up unrecorded is left to the orphan sweep.
/// </summary>
internal sealed class CandidateMinter(
    IHealingAvailabilityResolver availability,
    ICandidateWriteStore store,
    IHealingQuota quota,
    IPatchArtifactWriter files,
    IOutboxWriter outbox,
    IAuditTrail audit,
    ITenantDb db,
    ITenantScopeAccessor scopes,
    TimeProvider time,
    IOptionsMonitor<HealingOptions> options)
{
    private const string CandidateChanged = "healing.candidate_changed";
    private const string AuditAction = "healing_candidate.proposed";
    private const string Proposed = "proposed";

    private static readonly AuditActor SystemActor = new(AuditActorTypes.System, "system");

    /// <summary>Writes what the cap and the quota still allow; the caller commits.</summary>
    public async Task<CandidateMintResult> MintAsync(
        GenerateCandidatesPayload payload,
        CandidateBasis basis,
        IReadOnlyList<StoredCandidate> stored,
        CancellationToken cancellationToken)
    {
        if (await RecheckAsync(payload, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return new([], refused);
        }

        var ledger = await store.LedgerAsync(payload.IncidentId, cancellationToken).ConfigureAwait(false);
        var hashes = ledger.Select(row => row.CandidateHash).ToHashSet(StringComparer.Ordinal);
        var live = ledger.Count(row => row.Live);
        var minted = new List<string>(stored.Count);
        string? stop = null;

        var ownsAudit = !audit.HasUnit;
        using var unit = audit.BeginUnit();
        foreach (var candidate in stored)
        {
            if (hashes.Contains(candidate.Draft.Hash))
            {
                continue;
            }

            if (live >= CandidateGate.LiveCap)
            {
                stop = CandidateStop.CandidateCap;
                break;
            }

            if (!await quota.TryConsumeAsync(payload.ProjectId, cancellationToken).ConfigureAwait(false))
            {
                stop = CandidateStop.Quota;
                break;
            }

            await WriteAsync(payload, basis, candidate, cancellationToken).ConfigureAwait(false);
            live++;
            minted.Add(candidate.Draft.Proposal.New.Strategy);
        }

        if (ownsAudit && minted.Count > 0)
        {
            await audit.FlushAsync(scopes.Require().OrgId, db, cancellationToken).ConfigureAwait(false);
        }

        return new(minted, stop);
    }

    // The lock comes first: what is read after it cannot be changed by another generation or a label writer.
    private async Task<string?> RecheckAsync(GenerateCandidatesPayload payload, CancellationToken cancellationToken)
    {
        if (!await store.LockIncidentAsync(payload.ProjectId, payload.IncidentId, cancellationToken)
                .ConfigureAwait(false))
        {
            return CandidateStop.ContextNotReady;
        }

        if (!await CandidateGate.SwitchAllowsAsync(availability, payload.ProjectId, cancellationToken)
                .ConfigureAwait(false))
        {
            return CandidateStop.HealingDisabled;
        }

        var incident = await store.ReadIncidentAsync(payload.ProjectId, payload.IncidentId, cancellationToken)
            .ConfigureAwait(false);
        return incident is null ? CandidateStop.ContextNotReady : CandidateGate.LabelStop(incident);
    }

    private async Task WriteAsync(
        GenerateCandidatesPayload payload,
        CandidateBasis basis,
        StoredCandidate candidate,
        CancellationToken cancellationToken)
    {
        var id = Guid.CreateVersion7();
        var proposal = candidate.Draft.Proposal;

        await files.RecordAsync(candidate.File, cancellationToken).ConfigureAwait(false);
        await store.InsertAsync(
            new CandidateWrite(
                id,
                payload.ProjectId,
                payload.IncidentId,
                proposal.New.Strategy,
                candidate.Draft.Hash,
                basis.BaseRevision,
                basis.BaseContentHash,
                basis.ContextHash,
                LocatorRules.Version,
                basis.StepNo,
                basis.Old.ToJson().ToJsonString(),
                proposal.New.ToJson().ToJsonString(),
                candidate.File.ArtifactId,
                proposal.UniquenessProven ? "proven" : "not_proven",
                proposal.Confidence,
                JsonSerializer.Serialize(basis.RetrievalRefs),
                time.GetUtcNow().AddHours(options.CurrentValue.CandidateExpiryHours)),
            cancellationToken).ConfigureAwait(false);

        await outbox.EnqueueAsync(
            CandidateChanged,
            JsonSerializer.Serialize(new
            {
                org_id = payload.OrgId,
                project_id = payload.ProjectId,
                incident_id = payload.IncidentId,
                candidate_id = id,
                state = Proposed,
            }),
            "healing_candidate",
            id,
            $"healing:candidate:{id:D}:{Proposed}",
            cancellationToken).ConfigureAwait(false);

        audit.Describe(new AuditObject(
            "healing_candidate",
            id.ToString("D"),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["rule_id"] = LocatorRules.Version,
                ["outcome"] = Proposed,
            },
            ProjectId: payload.ProjectId));
        audit.Record(AuditAction, SystemActor);
    }
}
