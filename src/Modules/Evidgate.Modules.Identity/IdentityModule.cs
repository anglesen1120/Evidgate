using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.BuildingBlocks.Persistence.Secrets;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Agents;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Identity.Agents;
using Evidgate.Modules.Identity.Application;
using Evidgate.Modules.Identity.Application.Commands;
using Evidgate.Modules.Identity.Authorization;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Identity.DevLogin;
using Evidgate.Modules.Identity.Hosted;
using Evidgate.Modules.Identity.Infrastructure.Persistence;
using Evidgate.Modules.Identity.Invites;
using Evidgate.Modules.Identity.Login;
using Evidgate.Modules.Identity.Login.Entra;
using Evidgate.Modules.Identity.Login.Google;
using Evidgate.Modules.Identity.Login.MagicLink;
using Evidgate.Modules.Identity.Login.Settings;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Modules.Identity.Options;
using Evidgate.Modules.Identity.Sessions;
using Evidgate.Modules.Identity.Sessions.Http;
using Evidgate.Modules.Identity.SignUpSwitch;
using Evidgate.Modules.Identity.Tokens;
using Evidgate.Modules.Notifications.Contracts;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity;

/// <summary>
/// Composition seam of the Identity module (01.1.2-T2.1, 02.2.1-T2.2): internal by
/// design and reached through <c>InternalsVisibleTo</c> (00 §5.5).
/// </summary>
/// <remarks>
/// The module's read queries resolve their collaborators from the host's
/// registration: <c>ITenantDb</c> (the Dapper path over the ambient tenant scope)
/// comes from <c>AddEvidgateTenancy</c>, which every entry point already calls, and
/// Mediator's source generator registers the handlers themselves. T2.2 adds the two
/// pieces this module owns outright: the <see cref="IPermissionEvaluator"/> the C2
/// authorization stage resolves (replacing the pipeline's fail-closed default), the
/// EF write model of <c>role</c>/<c>role_permission</c> behind it, and the
/// <c>EVIDGATE__IDENTITY__*</c> options that flag the custom-role commands.
/// </remarks>
internal static class IdentityModule
{
    /// <summary>Registers the module's services in the calling host.</summary>
    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // 10.1.1-T2: the CI key material is a secret, so the provider and its
        // post-configurer are registered here too — a host that composes this module
        // without persistence still resolves the key material through ISecretProvider.
        services.AddEvidgateSecrets(configuration);

        // The feature flag of 02.2.1-T2.2 (RECOMMENDATIONS 02-Q3): built-in roles
        // only in V1, so the write commands answer 403 until it is turned on. Bound
        // and validated at boot like every other EVIDGATE__* group.
        services
            .AddOptions<IdentityOptions>()
            .Bind(configuration.GetSection(IdentityOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // The development-only sign-in. Bound like every other EVIDGATE__* group, but deliberately NOT
        // required: an unset secret is a legal configuration and simply leaves the route unmapped, which is
        // what every deployment outside a development host looks like. The secret is resolved through the
        // provider after the binder, as the session, invite and CI peppers are.
        services
            .AddOptions<DevLoginOptions>()
            .Bind(configuration.GetSection(DevLoginOptions.SectionName));
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IPostConfigureOptions<DevLoginOptions>, DevLoginOptionsSecretPostConfigure>());

        // The EF write model of role/role_permission (00 §5.5 C4): the flagged
        // custom-role commands of T2.2 are its only writers in V1.
        services.AddEvidgateDbContext<IdentityDbContext>(typeof(IdentityDbContext).Assembly);

        // 02.2.1-T2.2: the real evaluator replaces the pipeline's fail-closed
        // default. Replace, not TryAdd: the pipeline registers the deny-all first
        // and the module is the intentional owner of this seam, so the swap must
        // be explicit rather than a registration-order accident. A test's own
        // singleton registered afterwards still wins the single-resolve.
        //
        // W7-SEC-02: one instance answers both seams. The C2 gate resolves
        // IPermissionEvaluator and the write commands' self-escalation rule resolves
        // ICallerPermissionSet, and the set a command compares a grant against must be
        // the set the next request is evaluated with — two registrations could diverge
        // the moment one of them is substituted. `PermissionEvaluator` is therefore the
        // singleton and both interfaces project it; a host that substitutes the evaluator
        // substitutes the set with it (the test host's fakes implement both).
        services.TryAddSingleton<PermissionEvaluator>();
        services.Replace(ServiceDescriptor.Singleton<IPermissionEvaluator>(
            provider => provider.GetRequiredService<PermissionEvaluator>()));
        services.TryAddSingleton<ICallerPermissionSet>(
            provider => provider.GetRequiredService<PermissionEvaluator>());

        // 02.1.2-T1.2 (C2 stage 2): the membership commands' shape validators. The C2
        // validation behaviour resolves IEnumerable<IValidator<TMessage>> from DI, so
        // a validator that is not registered never runs; TryAddEnumerable keeps a
        // test's replacement for one message while the others stay registered.
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidator<InviteMemberCommand>, InviteMemberCommandValidator>());
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidator<UpdateMembershipCommand>, UpdateMembershipCommandValidator>());
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidator<GrantRoleCommand>, GrantRoleCommandValidator>());
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidator<RevokeRoleCommand>, RevokeRoleCommandValidator>());

        // 02.2.1-T2.2: the same stage for the flagged custom-role writes, so a
        // malformed body never opens a transaction (the stage-2 contract).
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidator<CreateRoleCommand>, CreateRoleCommandValidator>());
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidator<UpdateRoleCommand>, UpdateRoleCommandValidator>());

        // 02.1.2-T1.3: the exported directory contracts the login flow consumes —
        // member roles and pending invites (IIdentityDirectory) and the membership
        // lookup (IMembership). Stateless services over the ambient ITenantDb, whose
        // answers RLS scopes to the caller's tenant, so a singleton is safe.
        services.TryAddSingleton<ITenantAdminMailRecipients, TenantAdminMailRecipients>();
        services.TryAddSingleton<MembershipDirectory>();
        services.TryAddSingleton<IIdentityDirectory>(
            provider => provider.GetRequiredService<MembershipDirectory>());
        services.TryAddSingleton<IMembership>(
            provider => provider.GetRequiredService<MembershipDirectory>());

        // 02.1.1-T2 (AC8, T98): the org creator's founder membership, written by
        // Tenancy's CreateOrganization through this contract in the same transaction.
        services.TryAddSingleton<IOrganizationFounder, OrganizationFounder>();
        // The magic-link default a new organization copies when it is created; the org row is what sign-in reads.
        services.TryAddSingleton<IOrganizationSignInDefaults, OrganizationSignInDefaults>();

        services.AddCiAuthentication(configuration);
        services.AddApiTokens(configuration);
        services.AddAgentIdentities();
        services.AddHostedWorkerIdentity();
        services.AddInviteMinting(configuration);
        services.AddMagicLink(configuration);

        // 02.3.1-T1 (AC8): the federated login — EVIDGATE:Login and EVIDGATE:SESSION options, the
        // pending-login cookie, the one-time state record, the session store and the completion that issues
        // the session — then each provider's own registration. The login services come first so a provider
        // can rely on the cookie being registered; the routes resolve every ILoginProvider and answer 404
        // not_found for a value none is registered under.
        services.AddFederatedLogin(configuration);
        services.AddGoogleLogin(configuration);
        services.AddEntraLogin(configuration);

        // Staff can publish each provider's client; the deployment's own values apply until a secret is published.
        services.AddPlatformSettingsGroup(SignInSettings.Google);
        services.AddPlatformSettingsGroup(SignInSettings.Entra);
        services.AddPlatformSettingsGroup(MagicLinkDefaultSettings.Declare);
        services.TryAddSingleton<SignInSettingsCheck>();

        // 02.3.2-T1 (D2/D6): the request-path session layer. The antiforgery pair and its session binding, the
        // authenticator that reads the `__Host-evidgate_session` cookie (one statement per request, memoized in
        // HttpContext.Items, rotating first when the row demands it) and the caller seam that turns a live session
        // into a Member principal — which is also the host's typed refusal (`ICallerRefusalAuthenticator`), so a
        // revoked or expired cookie answers its own 401 instead of the pipeline's generic one.
        //
        // The caller seam is host-neutral (BuildingBlocks.Pipeline has no ASP.NET reference), so the current
        // request reaches it through IHttpContextAccessor.
        services.AddSessionAntiforgery();
        services.AddHttpContextAccessor();
        services.TryAddSingleton<ISessionRequestAuthenticator, SessionRequestAuthenticator>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICallerAuthenticator, SessionCallerAuthenticator>());

        // Platform staff sign-in: its own client, cookie, session rows and database role. Not an
        // ICallerAuthenticator, so a staff session never answers for a tenant route.
        services.AddOperatorSignIn(configuration);
        services.AddSignUpSwitchAdministration();
        services.AddTaskHandler<SupportGrantNotifyPayload, SupportGrantNotifyTaskHandler>();

        // 02.3.2-T2.1 (§7): the daily session sweeper — the `expired_at` stamp for reporting and the 30-day hard
        // delete of rows past their last deadline, both inside the owner-owned definers of 0048 that the store
        // calls; a platform task, so it takes no tenant scope.
        services.AddTaskHandler<SessionCleanupPayload, SessionCleanupTaskHandler>();
        services.AddTaskSchedule(SessionCleanupSweeps.Cleanup);

        return services;
    }

    /// <summary>
    /// The e-mail one-time link sign-in: options with the pepper resolved through <c>ISecretProvider</c>, the
    /// domain-separated HMACs, the 0167 store, both direct command handlers and the one bounded background mail
    /// dispatcher behind <see cref="IMagicLinkMail"/>. The dispatcher resolves the Notifications mailer optionally,
    /// so a host that does not compose Notifications answers 503 on the request route.
    /// </summary>
    private static IServiceCollection AddMagicLink(this IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<MagicLinkOptions>()
            .Bind(configuration.GetSection(MagicLinkOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<MagicLinkOptions>, MagicLinkOptionsValidator>());
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IPostConfigureOptions<MagicLinkOptions>, MagicLinkOptionsSecretPostConfigure>());

        services.TryAddSingleton<MagicLinkSecrets>();
        services.TryAddSingleton<MagicLinkStore>();
        services.TryAddSingleton<RequestMagicLinkCommandHandler>();
        services.TryAddSingleton<VerifyMagicLinkCommandHandler>();
        services.TryAddSingleton<MagicLinkMailDispatcher>();
        services.TryAddSingleton<IMagicLinkMail>(static provider => provider.GetRequiredService<MagicLinkMailDispatcher>());
        services.AddHostedService(static provider => provider.GetRequiredService<MagicLinkMailDispatcher>());

        return services;
    }

    /// <summary>
    /// 02.1.2-T2: the invite flow's pieces — the pepper seam and its options, the token carrier the
    /// routes read after dispatch, the expiry sweep of §7 (registered in both hosts like every module
    /// piece; only the Worker runs a schedule runner) and the binder the login flow calls (02.3.1-T2).
    /// </summary>
    private static IServiceCollection AddInviteMinting(this IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<InviteOptions>()
            .Bind(configuration.GetSection(InviteOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<InviteOptions>, InviteOptionsValidator>());
        // The pepper is a secret: resolved through ISecretProvider after the binder (which skips the
        // internal setter) and before validation runs, exactly as the session and CI peppers are.
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IPostConfigureOptions<InviteOptions>, InviteOptionsSecretPostConfigure>());

        services.TryAddSingleton<InviteSecrets>();

        // Singleton by necessity: Mediator resolves handlers from the root provider, so the carrier's
        // slot is an AsyncLocal, not a DI scope (see the type's remarks).
        services.TryAddSingleton<InviteSecretCarrier>();

        // The invite mail: the token sealed until the send path renders the link, the task handler that turns
        // a mint into one mail request, and the link source that resolves or refuses the link at send time.
        services.TryAddSingleton<InviteMailSecrets>();
        services.AddTaskHandler<InviteNotifyPayload, InviteNotifyTaskHandler>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<INotificationLinkSource, InviteLinkSource>());

        // The expiry sweep (02.1.2 §7): a bounded bulk `pending -> expired` on the database clock.
        services.AddTaskHandler<InviteExpiryPayload, InviteExpiryTaskHandler>();
        services.AddTaskSchedule(InviteExpirySweeps.Expire);

        // 02.3.1-T2 calls the binder. It opens and commits its own per-org tenant transactions,
        // so it must be called outside any open tenant scope (BeginAsync throws inside one;
        // 02.3.1-T2 hand-over); nothing in this PR calls it.
        services.TryAddSingleton<MembershipBinder>();
        services.TryAddSingleton<IMembershipBinder>(
            provider => provider.GetRequiredService<MembershipBinder>());

        return services;
    }

    /// <summary>
    /// Project API tokens: the lifetime bound the create command enforces, and the command's shape validator. The
    /// hashing, evaluator and tenant seams are the ones the CI and custom-role blocks already register, so a token
    /// peppers and authorizes through the same single instances as every other identity write.
    /// </summary>
    private static IServiceCollection AddApiTokens(this IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<ApiTokenOptions>()
            .Bind(configuration.GetSection(ApiTokenOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddPlatformSettingsGroup(ApiTokenSettings.Declare);
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidator<CreateApiTokenCommand>, CreateApiTokenCommandValidator>());

        // Bearer evg_ authentication of tenant routes; the request reaches it through IHttpContextAccessor.
        services.AddHttpContextAccessor();
        services.TryAddSingleton<ApiTokenStore>();
        services.TryAddSingleton<IApiTokenDenialAudit, ApiTokenDenialAudit>();
        services.TryAddSingleton<ApiTokenVerifier>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICallerAuthenticator, ApiTokenAuthenticator>());

        return services;
    }

    /// <summary>
    /// Hosted agents' own identities: the create validator, the agent token and its authenticator, and the sweep of
    /// spent assertion ids. The signing key and the rate limiter are the ones CI authentication registers.
    /// </summary>
    private static IServiceCollection AddAgentIdentities(this IServiceCollection services)
    {
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidator<CreateServiceIdentityCommand>, CreateServiceIdentityCommandValidator>());

        services.AddHttpContextAccessor();
        services.TryAddSingleton<ServiceIdentityStore>();
        services.TryAddSingleton<AgentTokens>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICallerAuthenticator, AgentAuthenticator>());

        services.AddTaskHandler<AgentTokenIssuePurgePayload, AgentTokenIssuePurgeTaskHandler>();
        services.AddTaskSchedule(AgentTokenIssueSweeps.Purge);

        return services;
    }

    /// <summary>
    /// Evidgate's hosted worker: its assertion exchange, its two tokens and their authenticators. The Worker host
    /// gets the job token issuer too, so handlers that inject it resolve in every host.
    /// </summary>
    private static IServiceCollection AddHostedWorkerIdentity(this IServiceCollection services)
    {
        services.TryAddSingleton<HostedTokens>();
        services.TryAddSingleton<IHostedJobTokenIssuer>(static provider => provider.GetRequiredService<HostedTokens>());
        services.TryAddSingleton<HostedWorkerStore>();
        services.TryAddSingleton<HostedWorkerTokenExchange>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICallerAuthenticator, HostedWorkerAuthenticator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICallerAuthenticator, HostedJobAuthenticator>());

        return services;
    }

    /// <summary>Project ingest-token exchange and producer bearer authentication.</summary>
    private static IServiceCollection AddCiAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<CiAuthOptions>()
            .Bind(configuration.GetSection(CiAuthOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<CiAuthOptions>, CiAuthOptionsValidator>());
        // 10.1.1-T2: the key material is resolved through ISecretProvider after the
        // binder (which skips the internal setters) and before validation runs.
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IPostConfigureOptions<CiAuthOptions>, CiAuthOptionsSecretPostConfigure>());

        // Every throttled pre-tenant route (login, link, invite, CI exchange) spends from one shared PostgreSQL
        // window table; each surface carries its own limit, window and key capacity, validated at boot.
        services
            .AddOptions<RateLimitOptions>()
            .Bind(configuration.GetSection(RateLimitOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<RateLimitOptions>, RateLimitOptionsValidator>());

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<CiSecrets>();
        services.TryAddSingleton<IShareTokens, ShareTokens>();
        services.TryAddSingleton<CiProducerTokens>();
        services.TryAddSingleton<ExchangeRateLimiter>();
        services.TryAddSingleton<ITrackerFilingBudget, TrackerFilingBudget>();
        services.TryAddSingleton<ICiResolver, NpgsqlCiResolver>();
        // `ci_producer` bearer tokens authenticate service callers for the tenant routes.
        services.AddSingleton<ICallerAuthenticator, CiProducerAuthenticator>();

        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidator<CreateIngestTokenCommand>, CreateIngestTokenCommandValidator>());

        return services;
    }
}
