using Evidgate.BuildingBlocks.Pipeline.Agents;

namespace Evidgate.BuildingBlocks.Pipeline.Authorization;

/// <summary>
/// Who is acting (00 §5.5 C2 stage 4, 02 §5): the C2 authorization stage resolves
/// the caller's permission through a different path per kind, so the kind is part
/// of the contract rather than an inferred property of the request.
/// </summary>
public enum PrincipalKind
{
    /// <summary>A human member of the org: roles come from <c>membership_role</c> (02 §4.1).</summary>
    Member,

    /// <summary>
    /// A service identity — the CI producer of FR-02-7. Its permission set travels in
    /// the token claims and is bounded by the catalogue.
    /// </summary>
    ServicePrincipal,

    /// <summary>
    /// Evidgate staff. No standing tenant access: 02.8.1's <c>support_grant</c> scope
    /// is what may open a tenant, and until it ships this path fails closed.
    /// </summary>
    Operator,

    /// <summary>
    /// A project automation token. Neither a member nor a CI producer: it is bound to one project and holds only
    /// what its creator still holds, minus the token deny set.
    /// </summary>
    ApiToken,

    /// <summary>
    /// A hosted agent's own service identity: one organization, one agent pool and no project. It holds only the
    /// agent token's claims, never a CI producer's.
    /// </summary>
    Agent,

    /// <summary>
    /// Evidgate's own hosted worker between jobs: it belongs to no organization and may only ask for a hosted job.
    /// </summary>
    HostedWorker,

    /// <summary>
    /// A hosted worker acting on the one job it claimed: bound to that job, its lease epoch and its organization.
    /// </summary>
    HostedJob,
}

/// <summary>
/// The authenticated caller of the current request, as the entry point resolved it
/// (02.6.2's principal-resolution step publishes it next to the request tenant,
/// exactly like <c>IRequestTenantContext</c>). The C2 authorization stage reads
/// this interface only: whether a member holds a permission is a tenant-row
/// question (the 02.2.1-T2 evaluator's SQL), whether a service identity holds one
/// is a claim-set question, and neither is answerable from the request body —
/// which is why the tenant id is also never taken from input (00 §5.5 C2).
/// </summary>
public interface IRequestPrincipal
{
    /// <summary>Which resolution path applies to this caller.</summary>
    PrincipalKind Kind { get; }

    /// <summary>The <c>user</c> the membership is bound to; set for <see cref="PrincipalKind.Member"/> only.</summary>
    Guid? UserId { get; }

    /// <summary>
    /// The single project a service token is scoped to (FR-02-7), or null for a
    /// member (membership is org-level in V1, 02.1.2 §4) and for an org-wide token.
    /// A request addressing another project is 403 <c>project_scope_mismatch</c>.
    /// </summary>
    Guid? ProjectScope { get; }

    /// <summary>
    /// The permission strings the token carries, for
    /// <see cref="PrincipalKind.ServicePrincipal"/>, <see cref="PrincipalKind.ApiToken"/> and
    /// <see cref="PrincipalKind.Agent"/>. The set must be a subset of the catalogue: a claim the catalogue does not
    /// declare denies the request.
    /// </summary>
    IReadOnlyCollection<string> ClaimedPermissions { get; }

    /// <summary>
    /// The provider-verified email of a <see cref="PrincipalKind.Member"/>, when the
    /// entry point resolved one (02.3.1 login), else null. Never taken from request
    /// input; 02.1.1's org creation binds the creator's membership to it (T98).
    /// </summary>
    string? VerifiedEmail { get; }

    /// <summary>The authenticated service credential id; for CI producers, the stable ingest-token id across exchanges.</summary>
    string? CredentialId { get; }

    /// <summary>
    /// The membership that created an <see cref="PrincipalKind.ApiToken"/>; null for every other kind. The
    /// membership row is the actor an action by the token is recorded as, and a re-invited member is a new row.
    /// </summary>
    Guid? TokenCreatorMembershipId { get; }

    /// <summary>The one agent pool of a <see cref="PrincipalKind.Agent"/>; null for every other kind.</summary>
    Guid? PoolId => null;

    /// <summary>What a <see cref="PrincipalKind.HostedJob"/> is confined to; null for every other kind.</summary>
    HostedJobBinding? HostedJob => null;
}

/// <summary>
/// The immutable caller of one request. Built through the factories below, which
/// enforce each kind's invariants (a member has a user and no claim set, a service
/// identity has a claim set, an operator has neither) so no stage has to guess
/// which fields a given kind actually carries.
/// </summary>
public sealed class RequestPrincipal : IRequestPrincipal
{
    private static readonly IReadOnlyCollection<string> NoPermissions = [];

    private RequestPrincipal(
        PrincipalKind kind,
        Guid? userId,
        Guid? projectScope,
        IReadOnlyCollection<string> claimedPermissions,
        string? verifiedEmail = null,
        string? credentialId = null,
        Guid? tokenCreatorMembershipId = null,
        Guid? poolId = null,
        HostedJobBinding? hostedJob = null)
    {
        PoolId = poolId;
        HostedJob = hostedJob;
        Kind = kind;
        UserId = userId;
        ProjectScope = projectScope;
        ClaimedPermissions = claimedPermissions;
        VerifiedEmail = verifiedEmail;
        CredentialId = credentialId;
        TokenCreatorMembershipId = tokenCreatorMembershipId;
    }

    /// <summary>A human member of the org the request runs as.</summary>
    public static RequestPrincipal Member(Guid userId, string? verifiedEmail = null) =>
        new(PrincipalKind.Member, userId, projectScope: null, NoPermissions, verifiedEmail);

    /// <summary>
    /// A service identity with its claimed permissions and optional project scope and credential id.
    /// </summary>
    public static RequestPrincipal Service(Guid? projectScope, IReadOnlyCollection<string> claimedPermissions, string? credentialId = null)
    {
        ArgumentNullException.ThrowIfNull(claimedPermissions);

        return new RequestPrincipal(PrincipalKind.ServicePrincipal, userId: null, projectScope, claimedPermissions, credentialId: credentialId);
    }

    /// <summary>A project API token whose secret has been verified.</summary>
    /// <param name="tokenId">The token row; audit rows and rate limits key on it.</param>
    /// <param name="projectId">The one project the token may act in.</param>
    /// <param name="permissions">Stored ∩ creator; the permission evaluator applies the token deny set.</param>
    /// <param name="creatorMembershipId">The membership whose creator holds the token's grants; a revoked membership is not it.</param>
    public static RequestPrincipal ApiToken(
        Guid tokenId,
        Guid projectId,
        IReadOnlyCollection<string> permissions,
        Guid? creatorMembershipId = null)
    {
        ArgumentNullException.ThrowIfNull(permissions);

        return new RequestPrincipal(
            PrincipalKind.ApiToken,
            userId: null,
            projectId,
            permissions,
            credentialId: tokenId.ToString("D"),
            tokenCreatorMembershipId: creatorMembershipId);
    }

    /// <summary>A hosted agent whose identity was proven, or is about to be verified by the token exchange.</summary>
    /// <param name="identityId">The service identity; audit rows key on it.</param>
    /// <param name="poolId">The one pool it belongs to.</param>
    /// <param name="permissions">The agent token's claims; none while the exchange is still verifying.</param>
    public static RequestPrincipal Agent(Guid identityId, Guid poolId, IReadOnlyCollection<string> permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);

        return new RequestPrincipal(
            PrincipalKind.Agent,
            userId: null,
            projectScope: null,
            permissions,
            credentialId: identityId.ToString("D"),
            poolId: poolId);
    }

    /// <summary>A hosted worker whose identity was proven.</summary>
    /// <param name="workerId">The platform's worker; audit rows key on it.</param>
    /// <param name="permissions">The worker token's claims.</param>
    public static RequestPrincipal HostedWorker(Guid workerId, IReadOnlyCollection<string> permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);

        return new RequestPrincipal(
            PrincipalKind.HostedWorker,
            userId: null,
            projectScope: null,
            permissions,
            credentialId: workerId.ToString("D"));
    }

    /// <summary>A hosted worker's job token: the worker, confined to one job of one project.</summary>
    /// <param name="workerId">The platform's worker.</param>
    /// <param name="binding">The job the token was issued for.</param>
    /// <param name="permissions">The job token's claims.</param>
    public static RequestPrincipal ForHostedJob(
        Guid workerId,
        HostedJobBinding binding,
        IReadOnlyCollection<string> permissions)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(permissions);

        return new RequestPrincipal(
            PrincipalKind.HostedJob,
            userId: null,
            binding.ProjectId,
            permissions,
            credentialId: workerId.ToString("D"),
            hostedJob: binding);
    }

    /// <summary>
    /// An Evidgate staff caller. 02.8.1 replaces this with the grant-carrying
    /// operator principal; until then the evaluator denies the kind outright.
    /// </summary>
    public static RequestPrincipal Operator() =>
        new(PrincipalKind.Operator, userId: null, projectScope: null, NoPermissions);

    /// <inheritdoc />
    public PrincipalKind Kind { get; }

    /// <inheritdoc />
    public Guid? UserId { get; }

    /// <inheritdoc />
    public Guid? ProjectScope { get; }

    /// <inheritdoc />
    public IReadOnlyCollection<string> ClaimedPermissions { get; }

    /// <inheritdoc />
    public string? VerifiedEmail { get; }

    /// <inheritdoc />
    public string? CredentialId { get; }

    /// <inheritdoc />
    public Guid? TokenCreatorMembershipId { get; }

    /// <inheritdoc />
    public Guid? PoolId { get; }

    /// <inheritdoc />
    public HostedJobBinding? HostedJob { get; }
}
