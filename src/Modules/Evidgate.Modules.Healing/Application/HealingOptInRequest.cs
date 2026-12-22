using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Mediator;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// <c>POST /v1/orgs/{o}/healing/optin-requests</c>: one member asks the tenant to consent to sending healing context
/// to the deployment's configured provider. A second, different member must approve before any send may use it.
/// </summary>
/// <param name="OrgId">The org from the route.</param>
/// <param name="Body">The raw request body, read under the route's cap and parsed in the handler.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record RequestHealingOptInCommand(
    Guid OrgId,
    [property: System.Text.Json.Serialization.JsonIgnore] ReadOnlyMemory<byte> Body,
    string IdempotencyKey)
    : ICommand<Result<HealingOptInView>>, IIdempotentCommand
{
    /// <summary>The operation the key is claimed for: stable across a rename.</summary>
    string IIdempotentCommand.Operation => "healing:optin:request";

    /// <summary>The request identity the idempotency store hashes, computed from <see cref="Body"/>.</summary>
    public string BodyHash => HealingOptInGuard.BodyHash(Body);
}

/// <summary>
/// Handler of <see cref="RequestHealingOptInCommand"/>: a signed-in member holding <c>healing:configure</c> names
/// the deployment's configured provider and a scope of live projects of the org, stale requests of the org are
/// closed first, and the insert conflicts while a requested or active consent holds the provider.
/// </summary>
[AuditedAction("healing.optin.request")]
[Permission(Permissions.Healing.Configure)]
internal sealed class RequestHealingOptInCommandHandler(
    HealingOptInStore store,
    IOptions<HealingProviderOptions> options,
    Lazy<ContractSchemaSet> schemas,
    IRequestPrincipalAccessor principals,
    ITenantScopeAccessor scopes,
    IAuditTrail audit,
    TimeProvider clock)
    : ICommandHandler<RequestHealingOptInCommand, Result<HealingOptInView>>
{
    /// <inheritdoc />
    public async ValueTask<Result<HealingOptInView>> Handle(
        RequestHealingOptInCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(
            ModuleName.Healing, nameof(RequestHealingOptInCommand));

        var (actor, document, refusal) = HealingOptInGuard.Open(
            principals, scopes, command.OrgId, command.Body, schemas.Value, ContractSchemaKeys.HealingOptInRequest);
        if (refusal is not null)
        {
            return Result.Failure<HealingOptInView>(refusal);
        }

        using (document)
        {
            var root = document!.RootElement;
            var provider = root.GetProperty("provider").GetString()!;
            if (options.Value.ProviderName is not { } configured
                || !string.Equals(provider, configured, StringComparison.Ordinal))
            {
                return Result.Failure<HealingOptInView>(HealingOptInErrors.Invalid(
                    "provider",
                    "unknown_provider",
                    "the consent must name the deployment's configured provider"));
            }

            var (scopeJson, scopeError) = await ScopeAsync(
                root.GetProperty("scope"), store, cancellationToken).ConfigureAwait(false);
            if (scopeError is not null)
            {
                return Result.Failure<HealingOptInView>(scopeError);
            }

            await store.ExpireStaleAsync(cancellationToken).ConfigureAwait(false);
            var row = await store.InsertRequestAsync(provider, scopeJson!, actor, cancellationToken)
                .ConfigureAwait(false);
            if (row is null)
            {
                return Result.Failure<HealingOptInView>(HealingOptInErrors.AlreadyRequested);
            }

            HealingOptInGuard.Describe(audit, row);

            return Result.Success(
                HealingOptInView.Of(row, clock.GetUtcNow()),
                StatusCodes.Status201Created);
        }
    }

    private static async Task<(string? Json, Error? Error)> ScopeAsync(
        JsonElement scope,
        HealingOptInStore store,
        CancellationToken cancellationToken)
    {
        if (scope.ValueKind != JsonValueKind.Object)
        {
            return (null, ScopeInvalid("scope", "malformed", "the scope must be an object"));
        }

        var hasAll = false;
        var hasProjects = false;
        var all = default(JsonElement);
        var projects = default(JsonElement);
        foreach (var member in scope.EnumerateObject())
        {
            if (member.NameEquals("all") && !hasAll)
            {
                hasAll = true;
                all = member.Value;
            }
            else if (member.NameEquals("projects") && !hasProjects)
            {
                hasProjects = true;
                projects = member.Value;
            }
            else
            {
                return (null, ScopeInvalid("scope", "not_allowed", "the scope is all or projects, not both or other members"));
            }
        }

        if (hasAll == hasProjects)
        {
            return (null, ScopeInvalid("scope", "malformed", "the scope is either all or projects"));
        }

        if (hasAll)
        {
            return all.ValueKind == JsonValueKind.True
                ? ("{\"all\":true}", null)
                : (null, ScopeInvalid("all", "malformed", "all must be true"));
        }

        return await ProjectScopeAsync(projects, store, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<(string? Json, Error? Error)> ProjectScopeAsync(
        JsonElement projects,
        HealingOptInStore store,
        CancellationToken cancellationToken)
    {
        if (projects.ValueKind != JsonValueKind.Array
            || projects.GetArrayLength() is < 1 or > 100)
        {
            return (null, ScopeInvalid("projects", "out_of_range", "projects must hold 1..100 project ids"));
        }

        var ids = new HashSet<Guid>();
        foreach (var item in projects.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String
                || !Guid.TryParseExact(item.GetString(), "D", out var id)
                || id == Guid.Empty)
            {
                return (null, ScopeInvalid("projects", "malformed", "projects must be project ids"));
            }

            ids.Add(id);
        }

        var ordered = ids.OrderBy(id => id.ToString("D"), StringComparer.Ordinal).ToArray();
        var live = await store.CountLiveProjectsAsync(ordered, cancellationToken).ConfigureAwait(false);
        if (live != ordered.Length)
        {
            return (null, ScopeInvalid("projects", "unknown_project", "every project must be a live project of this org"));
        }

        var json = "{\"projects\":[" + string.Join(',', ordered.Select(id => $"\"{id:D}\"")) + "]}";
        return (json, null);
    }

    private static Error ScopeInvalid(string path, string reason, string message) =>
        HealingOptInErrors.Invalid(path, reason, message);
}
