using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Identity.Domain;
using Evidgate.Modules.Identity.Login;
using Evidgate.Modules.Identity.Login.Audit;
using Evidgate.Modules.Identity.Login.Persistence;
using Evidgate.Modules.Tenancy.Contracts;
using Evidgate.Modules.Usage.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Evidgate.Modules.Identity.SignUp;

/// <summary>
/// Makes the account, its workspace, its first project, its free plan and its acceptance rows in ONE transaction of
/// the new organization: a refusal at any step leaves no row, not even a user.
/// </summary>
/// <param name="released">The documents an acceptance is checked against.</param>
/// <param name="tenantScopes">Opens the new organization's transaction.</param>
/// <param name="db">The Dapper path over that transaction.</param>
/// <param name="founder">Gives the new account its roles.</param>
/// <param name="audit">The organization's audit chain.</param>
/// <param name="services">The workspace and plan seams are request-scoped, the login handler is not.</param>
internal sealed class SignUpProvisioner(
    IReleasedDocuments released,
    ITenantScopeFactory tenantScopes,
    ITenantDb db,
    IOrganizationFounder founder,
    IAuditTrail audit,
    IServiceScopeFactory services)
{
    private const string GoogleProvider = "google";

    /// <summary>
    /// Null when the sign-in should go on: the workspace now exists, or the account already had one. Otherwise the
    /// refusal, with nothing written.
    /// </summary>
    public async ValueTask<Error?> ProvisionAsync(
        VerifiedIdentity identity,
        SignUpAcceptance acceptance,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(acceptance);

        if (identity.Provider != GoogleProvider
            || !identity.EmailVerified
            || string.IsNullOrEmpty(identity.Email)
            || !InviteEmail.IsValid(identity.Email))
        {
            return SignUpErrors.Count(SignUpErrors.EmailUnverified);
        }

        if (acceptance.Check(released) is { } refused)
        {
            return SignUpErrors.Count(refused);
        }

        var orgId = Guid.CreateVersion7();

        await using var request = services.CreateAsyncScope();
        // Read before the transaction opens, so a sign-up never holds one pooled connection while asking for another.
        var magicLinkEnabled = await request.ServiceProvider.GetRequiredService<IOrganizationSignInDefaults>()
            .MagicLinkEnabledAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var tenant = await tenantScopes
            .BeginAsync(orgId, projectId: null, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);

        var user = await UpsertAccountAsync(tenant, identity, cancellationToken).ConfigureAwait(false);
        if (!user.IsActive)
        {
            return SignUpErrors.Count(LoginErrors.AccountDisabled);
        }

        var workspace = await request.ServiceProvider.GetRequiredService<IPersonalWorkspaces>()
            .CreateAsync(orgId, magicLinkEnabled, cancellationToken)
            .ConfigureAwait(false);

        // Asked after the organization row exists; it holds the platform lock until this transaction ends.
        var admission = await db.ScalarAsync<string>(
                "select evidgate.sign_up_admit(@org_id, @user_id)",
                new { org_id = orgId, user_id = user.UserId },
                cancellationToken)
            .ConfigureAwait(false);

        switch (admission)
        {
            case "admitted":
                break;
            case "already":
                EvidgateTelemetry.RecordSignUp("already");
                return null;
            case "full":
                return SignUpErrors.Count(SignUpErrors.Full);
            default:
                return SignUpErrors.Count(SignUpErrors.Closed);
        }

        await founder.GrantFounderAsync(orgId, user.UserId, identity.Email, cancellationToken).ConfigureAwait(false);

        var plans = request.ServiceProvider.GetRequiredService<IFreePlanAssigner>();
        if (await plans.AssignAsync(orgId, cancellationToken).ConfigureAwait(false) is null)
        {
            EvidgateTelemetry.RecordSignUp("plan_missing");
            return SignUpErrors.Closed;
        }

        await RecordAsync(workspace, user.UserId, acceptance, cancellationToken).ConfigureAwait(false);

        tenant.AfterCommit(static () => EvidgateTelemetry.RecordSignUp("created"));
        await tenant.CommitAsync(cancellationToken).ConfigureAwait(false);

        return null;
    }

    private static async ValueTask<LoginUser> UpsertAccountAsync(
        ITenantScope tenant,
        VerifiedIdentity identity,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand
        {
            Connection = tenant.Connection,
            Transaction = tenant.Transaction,
        };

        return await NpgsqlLoginIdentityStore.UpsertAsync(command, identity, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("an identity with a verified address was neither found nor made");
    }

    /// <summary>The acceptance rows and the two audit rows, before the commit that makes them true.</summary>
    private async ValueTask RecordAsync(
        PersonalWorkspace workspace,
        Guid userId,
        SignUpAcceptance acceptance,
        CancellationToken cancellationToken)
    {
        var orgId = workspace.OrganizationId;

        await AcceptAsync(orgId, userId, ReleasedDocuments.Terms, acceptance.Terms!, cancellationToken).ConfigureAwait(false);
        await AcceptAsync(orgId, userId, ReleasedDocuments.Privacy, acceptance.Privacy!, cancellationToken).ConfigureAwait(false);

        var actor = new AuditActor(AuditActorTypes.User, userId.ToString("D"));
        var provider = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [IdentityAuditWriter.ProviderMetadataKey] = GoogleProvider,
        };

        using var unit = audit.BeginUnit();

        audit.Describe(new AuditObject("organization", orgId.ToString("D"), Metadata: provider));
        audit.Record("organization.sign_up", actor);
        audit.Describe(new AuditObject("project", workspace.ProjectId.ToString("D"), ProjectId: workspace.ProjectId));
        audit.Record("project.create", actor);

        await audit.FlushAsync(orgId, db, cancellationToken).ConfigureAwait(false);
    }

    private Task<int> AcceptAsync(
        Guid orgId,
        Guid userId,
        string document,
        AcceptedDocument accepted,
        CancellationToken cancellationToken) =>
        db.ExecuteAsync(
            "insert into public.legal_acceptance (id, org_id, user_id, document, version, sha256, language) "
            + "values (@id, @org_id, @user_id, @document, @version, @sha256, @language)",
            new
            {
                id = Guid.CreateVersion7(),
                org_id = orgId,
                user_id = userId,
                document,
                version = accepted.Version,
                sha256 = accepted.Sha256,
                language = accepted.Language,
            },
            cancellationToken);
}
