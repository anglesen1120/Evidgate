namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>
/// The body of <c>GET /v1/runs/{r}</c> (05.3.1 §5, AC7; identity block added by 05.2.2-T1, 00 §8.1): where one run
/// stands in the state machine, which evidence revision its current verdict was frozen from, its optimistic-concurrency
/// token, its purpose, the identity it permanently records, and — since F44 (S143) — the release inputs its creation
/// locked (the pinned manifest, its suite and policy revisions, its environment revision and the producer slots it
/// registered). The wire names are <c>run_id</c>, <c>state</c>, <c>current_evidence_revision_id</c>, <c>version</c>,
/// <c>purpose</c>, <c>ref</c>, <c>unverified_ref</c>, <c>manifest_hash</c>, <c>suite_revision_id</c>,
/// <c>policy_revision_id</c>, <c>environment</c>, <c>shard_count</c>, <c>declared_producers</c>, <c>producers</c>,
/// <c>releases</c>, <c>after_cancel_events</c> and <c>state_history</c> (the host's <c>SnakeCaseLower</c> policy).
/// Another tenant's — or, for a project-scoped credential, another project's — run is <c>404 not_found</c>, the same
/// code and body as an unknown id (00 §5.4).
/// <para>
/// Every member is required and comes from a stored column: nothing here is a placeholder. Evidence
/// <c>completeness</c>/<c>missing[]</c> are a later, separate read (09.3.1-T3 with 07.5.2), not part of this body.
/// </para>
/// </summary>
/// <param name="RunId">The run.</param>
/// <param name="State">Its state, one of the 00 §8.1 vocabulary.</param>
/// <param name="CurrentEvidenceRevisionId">
/// The evidence revision the run's current verdict is computed from; null while no revision has been frozen yet
/// (05.3.2-T5 owns the pointer and the write side, this story exposes the column).
/// </param>
/// <param name="Version">The optimistic-concurrency token (00 §5.5 C4); a transition against a stale value is 412.</param>
/// <param name="Purpose">
/// The run's purpose, <c>regular</c> or <c>replay</c> (T67, 05.2.1-T5). A replay run is 05.3.1's read-model hook for
/// 09's regression-count exclusion; the column is written once by the create handler and never updated.
/// </param>
/// <param name="Ref">
/// What the run was created for (05.2.2 §5, AC1–AC3). Every member is present; the ones no source supplied are null,
/// and <see cref="RunRef.IsFork"/> is always a boolean. 05.2.2-T3.2 adds the derived <c>advisory_only</c> member on
/// top of this block, not here.
/// </param>
/// <param name="UnverifiedRef">
/// True when any ref member was supplied: all stored identity values are producer-declared. False without identity.
/// A declared non-fork default-branch or configured release-branch-glob match may gate;
/// declared forks are advisory-only and never bind to a release.
/// </param>
/// <param name="ManifestHash">
/// The pinned manifest's <c>manifest_hash</c> (F44, S143), joined from <c>manifest</c> through the run's
/// <c>manifest_id</c>. Never null on a stored run: the column and its foreign key are not nullable (0031).
/// </param>
/// <param name="SuiteRevisionId">
/// The suite revision the run locked at creation — the run's own column (0031), not a re-read of the manifest.
/// </param>
/// <param name="PolicyRevisionId">
/// The policy revision the run pinned (07.1.1-T4.2); null for a run created while its project had no active
/// revision, and never moved by a later activation.
/// </param>
/// <param name="Environment">The environment revision the run locked; its identity only, never its content.</param>
/// <param name="ShardCount">
/// How many producer slots the run registered — one per manifest shard (0029/0031); zero for a run whose slots were
/// never registered.
/// </param>
/// <param name="DeclaredProducers">
/// The run's producer slot ids in <c>shard_index</c> order, the values the manifest's shards declare
/// (<c>shard-&lt;n&gt;</c>, written at run creation, 0029).
/// </param>
/// <param name="Producers">
/// One item per <c>producer_slot</c> row of the run, in <c>shard_index</c> order — the same order as
/// <see cref="DeclaredProducers"/>, whose ids this list repeats with the slot's recorded state. Empty for a run that
/// registered no slot, never null; at most <c>256</c> items, the count the slot table's own check bounds.
/// </param>
/// <param name="Releases">
/// The releases the run is bound to, one item per stored <c>release_run</c> row, ordered by that row's
/// <c>created_at</c> then id. An unbound run carries an empty array — never null — and a release of another tenant,
/// or of a sibling project the bind path refused, is never listed.
/// </param>
/// <param name="AfterCancelEvents">
/// How many of the run's <c>event</c> rows are flagged <c>after_cancel</c>: late events a canceled run kept accepting.
/// It counts events, not case attempts, and a run with none reports zero.
/// </param>
/// <param name="StateHistory">
/// The run's recorded transitions, oldest first, from the table the write trigger appends to; the creation row — the
/// one with no from state — is the marker that the history is known, so it is never served. An empty array is a run
/// whose history is known and which has not transitioned yet; null is a run created before that table existed, whose
/// history nothing can reconstruct. At most <c>64</c> items are served.
/// </param>
/// <param name="CaptureControl">
/// What the run's producers declared about applying the capture configuration: <c>capture_uncontrolled</c> when any
/// declared it cannot, <c>controlled</c> once every slot registered a capability that declares it can or omits the
/// flag, <c>unknown</c> otherwise. An observability label: it moves no state, completeness or decision.
/// </param>
/// <param name="CaptureConfigStored">False for a run created before runs stored their capture configuration.</param>
/// <param name="ParentRunId">The run this rerun was created from, or null for an ordinary create (05.5.1).</param>
/// <param name="RerunScope"><c>full</c> or <c>failed_subset</c> for a rerun, or null for an ordinary create.</param>
/// <param name="AgentPool">
/// The agent pool the run's job is queued on, or null for a run with no job. An agent run's <c>pool_key</c> is
/// null when the caller holds no <c>agent_pool:read</c> permission.
/// </param>
/// <param name="HostedRequest">The hosted request the run was created by, or null for every other run.</param>
public sealed record RunStateDto(
    Guid RunId,
    string State,
    Guid? CurrentEvidenceRevisionId,
    int Version,
    string Purpose,
    RunRef Ref,
    bool UnverifiedRef,
    string ManifestHash,
    Guid SuiteRevisionId,
    Guid? PolicyRevisionId,
    RunEnvironmentRef Environment,
    int ShardCount,
    IReadOnlyList<string> DeclaredProducers,
    IReadOnlyList<RunProducerSlot> Producers,
    IReadOnlyList<RunReleaseRef> Releases,
    int AfterCancelEvents,
    IReadOnlyList<RunStateTransition>? StateHistory,
    RunAttemptCounts Counts,
    RunAttemptPage ExecutionsPage,
    string CaptureControl,
    bool CaptureConfigStored,
    Guid? ParentRunId,
    string? RerunScope,
    RunAgentPool? AgentPool = null,
    HostedRunView? HostedRequest = null)
{
    /// <summary>
    /// The run's advisory label, derived from <see cref="RunRef.IsFork"/> and never stored separately: a fork run is
    /// judged and shown but never bound to a release and never passes a gating policy.
    /// </summary>
    public bool AdvisoryOnly => Ref.IsFork;
}

/// <summary>
/// The run's queued agent job in the read model: present for a run that has a job and null for a CI run. The key
/// is reported only to a caller holding <c>agent_pool:read</c>; otherwise <c>pool_key</c> is null.
/// </summary>
/// <param name="PoolKey">The pool's key, or null without the permission.</param>
public sealed record RunAgentPool(string? PoolKey);

/// <summary>
/// The run's case attempts counted by normalised status (00 §8.5), in one grouped pass so the run detail stays
/// constant-size however many tests the run holds. Every member is required and a status with no attempt is zero.
/// </summary>
/// <param name="Passed">Attempts normalised to <c>passed</c>.</param>
/// <param name="Failed">Attempts normalised to <c>failed</c>.</param>
/// <param name="Skipped">Attempts normalised to <c>skipped</c>.</param>
/// <param name="TimedOut">Attempts normalised to <c>timed_out</c>.</param>
/// <param name="Error">Attempts normalised to <c>error</c>.</param>
/// <param name="Blocked">Attempts normalised to <c>blocked</c>.</param>
public sealed record RunAttemptCounts(int Passed, int Failed, int Skipped, int TimedOut, int Error, int Blocked);

/// <summary>
/// One producer slot of a run (<c>GET /v1/runs/{r}</c>): the slot's recorded state and what its producers actually
/// sent. The wire names are <c>producer_id</c>, <c>identity_state</c>, <c>finalize_status</c>, <c>last_sequence</c>,
/// <c>count</c>, <c>expected</c>, <c>stale_epoch_events</c> and <c>after_cancel_events</c>; all eight are required,
/// and only <c>expected</c> is nullable. The binding itself is never served: <c>identity_state</c> says whether the
/// slot holds a token identity, not the identity's value.
/// <para>
/// The two counts of late events are informational, like the run-level <c>after_cancel_events</c>: nothing derives
/// completeness from them. <c>count</c> against <c>expected</c> is a mismatch only once the slot has finalized, and
/// the reader reports both values as stored rather than a derived flag.
/// </para>
/// </summary>
/// <param name="ProducerId">The slot's producer id, the one the manifest's shard declares (<c>producer_slot.producer_id</c>).</param>
/// <param name="IdentityState">
/// <c>bound</c> when the slot holds a token identity, <c>unbound</c> when it holds none. The bind writes the
/// identity together with its CI run reference in one update, so those are the only two states the column can hold;
/// the identity's value is never served.
/// </param>
/// <param name="FinalizeStatus">
/// <c>open</c> until the slot finalizes, <c>finalized</c> once <c>closed_at</c> is set — the same write that stores
/// the declared values, so a finalized slot always carries <see cref="Expected"/>.
/// </param>
/// <param name="LastSequence">The highest producer sequence the slot recorded (<c>producer_slot.last_sequence</c>).</param>
/// <param name="Count">
/// How many <c>event</c> rows the slot recorded, whatever their flags; zero for a slot that sent nothing yet.
/// </param>
/// <param name="Expected">
/// The event count the producer declared when it finalized the slot (<c>producer_slot.declared_count</c>); null
/// while the slot is open, because an open slot declares nothing.
/// </param>
/// <param name="StaleEpochEvents">How many of the slot's events arrived under a superseded epoch (<c>event.stale</c>).</param>
/// <param name="AfterCancelEvents">
/// How many of the slot's events arrived after the run was canceled (<c>event.after_cancel</c>); zero unless the run
/// is canceled.
/// </param>
public sealed record RunProducerSlot(
    string ProducerId,
    string IdentityState,
    string FinalizeStatus,
    long LastSequence,
    long Count,
    long? Expected,
    long StaleEpochEvents,
    long AfterCancelEvents);

/// <summary>
/// One recorded transition of a run (<c>GET /v1/runs/{r}</c>): the state it left, the state it entered and when the
/// database recorded the move. The wire names are <c>from_state</c>, <c>to_state</c> and <c>occurred_at</c>, and all
/// three are required — the creation row, which has no from state, is the marker and is never served.
/// </summary>
/// <param name="FromState">The state the run left, one of the 00 §8.1 vocabulary; never null in a served item.</param>
/// <param name="ToState">The state the run entered, one of the same vocabulary.</param>
/// <param name="OccurredAt">
/// The database clock time the transition was recorded, so two values of one run are ordered by the row's sequence,
/// which a clock that steps backwards would not preserve.
/// </param>
public sealed record RunStateTransition(string FromState, string ToState, DateTimeOffset OccurredAt);

/// <summary>
/// One release a run is bound to (<c>GET /v1/runs/{r}</c>): the release's id and name, and the component key the stored
/// binding covers, so a run bound to a three-component release carries three items of one release. The wire names are
/// <c>release_id</c>, <c>release_name</c> and <c>component_key</c>.
/// </summary>
/// <param name="ReleaseId"><c>release.id</c> the run is bound to.</param>
/// <param name="ReleaseName">The release's declared name (<c>release.name</c>).</param>
/// <param name="ComponentKey">The release component this binding row covers.</param>
public sealed record RunReleaseRef(Guid ReleaseId, string ReleaseName, string ComponentKey);

/// <summary>
/// The run's pinned environment revision (<c>GET /v1/runs/{r}</c>, F44, S143): the identity of the
/// <c>environment_revision</c> row the run locked, joined through <c>run.environment_revision_id</c> (not null, FK
/// <c>run_environment_revision_fk</c>, 0031), plus the environment's own key. The wire names are <c>revision_id</c>,
/// <c>environment_id</c>, <c>environment_key</c>, <c>revision_no</c> and <c>revision_hash</c>, and every one is
/// required. No <c>secret_refs</c>, no <c>base_urls</c>, no <c>dependency_versions</c>: the run detail names the
/// revision, it does not re-publish its content (<c>GET /v1/environment-revisions/{id}</c> does that).
/// </summary>
/// <param name="RevisionId"><c>environment_revision.id</c>.</param>
/// <param name="EnvironmentId"><c>environment_revision.environment_id</c>.</param>
/// <param name="EnvironmentKey">The environment's key (<c>environment.environment_key</c>, 0024).</param>
/// <param name="RevisionNo"><c>environment_revision.revision_no</c>, 1-based per environment.</param>
/// <param name="RevisionHash">
/// <c>environment_revision.revision_hash</c> — the RFC 8785 content hash pinned by the run.
/// </param>
public sealed record RunEnvironmentRef(
    Guid RevisionId,
    Guid EnvironmentId,
    string EnvironmentKey,
    int RevisionNo,
    string RevisionHash);

/// <summary>
/// The identity a run records (05.2.2 §4–§5): the seven wire members <c>kind</c>, <c>name</c>, <c>pr_number</c>,
/// <c>head_sha</c>, <c>base_sha</c>, <c>trigger_event</c>, <c>is_fork</c>. The names drop the <c>ref_</c> column
/// prefix, and the three reserved words of the 00 §7 identifier contract stay snake_case on the wire
/// (<c>pr_number</c>, <c>head_sha</c>, <c>base_sha</c>, <c>trigger_event</c>).
/// <para>
/// The values are written once by the create handler and are immutable afterwards (the migration's trigger, AC5). A
/// member no source supplied is null, so a run created without an identity carries the block with every value null and
/// <see cref="IsFork"/> false.
/// </para>
/// </summary>
/// <param name="Kind">
/// <c>branch</c>, <c>tag</c> or <c>pull_request</c>, or null when nothing identified the ref; the read model reports a
/// fork run as <c>fork</c> in 05.2.2-T3's label.
/// </param>
/// <param name="Name">
/// The ref's name: the branch of <c>refs/heads/&lt;n&gt;</c>, the tag of <c>refs/tags/&lt;n&gt;</c>, or GitHub's
/// <c>GITHUB_REF_NAME</c> form for a pull request (<c>&lt;N&gt;/merge</c>). At most 255 characters.
/// </param>
/// <param name="PrNumber">The pull request number of a <c>pull_request</c> identity; null otherwise.</param>
/// <param name="HeadSha">
/// The commit the producer declares the run was built from (<c>^[0-9a-f]{40}([0-9a-f]{24})?$</c>).
/// </param>
/// <param name="BaseSha">The base commit; only the request body can supply one.</param>
/// <param name="TriggerEvent"><c>push</c>, <c>pull_request</c>, <c>schedule</c>, <c>manual</c> or <c>dispatch</c>; only the request body can supply one.</param>
/// <param name="IsFork">
/// True when the producer declares a fork; advisory-only and never bound to a release or counted by a gating policy.
/// </param>
public sealed record RunRef(
    string? Kind,
    string? Name,
    int? PrNumber,
    string? HeadSha,
    string? BaseSha,
    string? TriggerEvent,
    bool IsFork);
