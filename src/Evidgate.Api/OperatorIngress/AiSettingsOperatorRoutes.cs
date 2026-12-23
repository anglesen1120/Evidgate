using System.Globalization;
using System.Text.Json;
using Evidgate.Api.Endpoints;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Identity.Endpoints;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Modules.Identity.Operators.Settings;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Evidgate.Api.OperatorIngress;

/// <summary>
/// The AI group of the operator console: one view of the provider, the catalog, the published settings, the daily
/// ceiling and the platform switch, and the writes of the last two. Models and the provider key are published through
/// the settings route of the <c>ai</c> group.
/// </summary>
internal static class AiSettingsOperatorRoutes
{
    private const string CapUnits = "micro_credit";

    /// <summary>Maps the AI routes on the operator ingress.</summary>
    internal static void MapAiSettingsOperatorEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var reads = app.MapGroup("/internal/operator")
            .ExcludeFromDescription()
            .RequireOperatorAccess(OperatorAccess.Session)
            .AddEndpointFilter<ResultEndpointFilter>();
        reads.MapGet("/ai", ViewAsync);

        var writes = app.MapGroup("/internal/operator")
            .ExcludeFromDescription()
            .RequireOperatorStaffCommand()
            .AddEndpointFilter<ResultEndpointFilter>();
        writes.MapPut("/ai-spend/global-cap", SetDailyCapAsync)
            .WithMetadata(new RequestBodyLimitMetadata(OperatorRequests.MaxBodyBytes, SchemaKey: null, HandlerOwned: false));
        writes.MapPost("/healing/switch", SetSwitchAsync)
            .WithMetadata(new RequestBodyLimitMetadata(OperatorRequests.MaxBodyBytes, SchemaKey: null, HandlerOwned: false));
    }

    private static async Task<Result<AiSettingsResponse>> ViewAsync(
        HttpContext context,
        PlatformSettingsAdministration settings,
        AiModelCatalog catalog,
        HealingSystemSwitchReader switches,
        IOptions<HealingProviderOptions> provider,
        ISecretProvider secrets)
    {
        var models = await settings.ViewAsync(context, AiSettingsContract.Group, context.RequestAborted).ConfigureAwait(false);
        if (!models.IsSuccess)
        {
            return Result.Failure<AiSettingsResponse>(models.Error!);
        }

        var spend = await settings.ViewAsync(context, AiSettingsContract.SpendGroup, context.RequestAborted)
            .ConfigureAwait(false);
        if (!spend.IsSuccess)
        {
            return Result.Failure<AiSettingsResponse>(spend.Error!);
        }

        // Each part carries the tag its own write expects; the response as a whole has none.
        context.Response.Headers.Remove(HeaderNames.ETag);
        var current = await switches.ReadAsync(context.RequestAborted).ConfigureAwait(false);

        return Result.Success(new AiSettingsResponse(
            new AiProviderResponse(provider.Value.ProviderName, provider.Value.Kind.ToString().ToLowerInvariant()),
            new AiCatalogResponse(
                catalog.Version, [.. catalog.Models.Select(model => new AiModelResponse(model.Id, model.ReserveMicro))]),
            new AiModelSettingsResponse(
                Tag(models.Value.Revision.Id), models.Value.Revision, models.Value.Fields,
                await KeyStatusAsync(models.Value.Secrets, secrets, provider.Value, context.RequestAborted)
                    .ConfigureAwait(false)),
            new AiDailyCapResponse(
                Tag(spend.Value.Revision.Id), spend.Value.Revision, CapInForce(spend.Value.Fields, provider.Value), CapUnits),
            new AiSwitchResponse(
                Tag(current?.Version ?? 0), current?.Mode, current?.Reason, current?.At, current?.Version ?? 0),
            new AiPermissionsResponse(CanPublish: true, CanRaiseCap: false, CanSetSwitch: true)));
    }

    // A key the deployment supplies is in use until one is published, so it counts as configured.
    private static async Task<IReadOnlyDictionary<string, SettingsSecretStatus>> KeyStatusAsync(
        IReadOnlyDictionary<string, SettingsSecretStatus> published,
        ISecretProvider secrets,
        HealingProviderOptions provider,
        CancellationToken cancellationToken)
    {
        if (published[AiSettingsContract.ProviderKey].Configured
            || provider.Kind != HealingProviderKind.Http
            || (await HealingLlmApiKeyHandler.ReadKeyAsync(secrets, provider, cancellationToken).ConfigureAwait(false))
                .Fault is not null)
        {
            return published;
        }

        return new Dictionary<string, SettingsSecretStatus>(published, StringComparer.Ordinal)
        {
            [AiSettingsContract.ProviderKey] = new SettingsSecretStatus(true, null),
        };
    }

    private static long? CapInForce(JsonElement fields, HealingProviderOptions provider)
    {
        var cap = AiSettingsGroups.EffectiveCapMicro(
            fields.GetProperty(AiSettingsContract.DailyCapMicro).GetInt64(), provider);
        return cap == AiSettingsGroups.UnboundedCapMicro ? null : cap;
    }

    private static async Task<Result<SettingsView>> SetDailyCapAsync(
        HttpContext context, PlatformSettingsAdministration settings)
    {
        if (PlatformSettingsOperatorRoutes.ExpectedRevision(context, out var expected) is { } precondition)
        {
            return Result.Failure<SettingsView>(precondition);
        }

        // The group's own validation judges the object: one field, a whole number, never above the current one.
        return await OperatorRequests.BodyAsync(context).ConfigureAwait(false) is { } body
            ? await settings
                .PublishAsync(
                    context,
                    AiSettingsContract.SpendGroup,
                    expected,
                    new SettingsPublishRequest(body, new Dictionary<string, string>(StringComparer.Ordinal)),
                    context.RequestAborted)
                .ConfigureAwait(false)
            : Result.Failure<SettingsView>(OperatorRequests.InvalidBody(
                "the request body must be a JSON object with \"daily_cap_micro\""));
    }

    private static async Task<Result<HealingSwitchView>> SetSwitchAsync(
        HttpContext context,
        HealingSystemSwitchWriter writer,
        OperatorSessions sessions,
        OperatorSessionStore store)
    {
        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<HealingSwitchView>(SignIn);
        }

        if (ExpectedVersion(context, out var expected) is { } precondition)
        {
            return Result.Failure<HealingSwitchView>(precondition);
        }

        if (await SwitchRequestAsync(context).ConfigureAwait(false) is not { } request)
        {
            return Result.Failure<HealingSwitchView>(OperatorRequests.InvalidBody(
                "the request body must be a JSON object with \"mode\" and optionally \"reason\""));
        }

        var written = await writer
            .SetAsync(
                store.DataSource,
                hashes,
                request.Mode,
                request.Reason,
                expected,
                SupportRequestIds.RequestId,
                context.RequestAborted)
            .ConfigureAwait(false);

        switch (written.Refusal)
        {
            case HealingSystemSwitchRefusal.None:
                context.Response.Headers.ETag = Tag(written.Switch!.Version);
                return Result.Success(written.Switch);
            case HealingSystemSwitchRefusal.Invalid:
                return Result.Failure<HealingSwitchView>(written.Error!);
            case HealingSystemSwitchRefusal.Stale:
                return Result.Failure<HealingSwitchView>(
                    Error.PreconditionFailed("the switch changed since you read it; read it again"));
            default:
                return Result.Failure<HealingSwitchView>(SignIn);
        }
    }

    private static Error SignIn { get; } = new(
        ApiErrorCode.Unauthenticated, "sign in to the operator console", StatusCodes.Status401Unauthorized);

    private static async Task<HealingSystemSwitchRequest?> SwitchRequestAsync(HttpContext context)
    {
        if (await OperatorRequests.BodyAsync(context).ConfigureAwait(false) is not { ValueKind: JsonValueKind.Object } body)
        {
            return null;
        }

        try
        {
            return body.Deserialize<HealingSystemSwitchRequest>(JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The switch row's version, 0 while there is no row.
    private static Error? ExpectedVersion(HttpContext context, out int expected)
    {
        expected = 0;
        return OperatorRequests.ExpectedTag(context, out var tag) is { } error
            ? error
            : int.TryParse(tag, NumberStyles.None, CultureInfo.InvariantCulture, out expected)
                ? null
                : OperatorRequests.InvalidTag;
    }

    private static string Tag(Guid revision) => $"\"{revision:D}\"";

    private static string Tag(int version) => string.Create(CultureInfo.InvariantCulture, $"\"{version}\"");
}

/// <summary>
/// The body of <c>POST /internal/operator/healing/switch</c>: the platform-wide mode and its reason. Who set it is
/// never in the body: it is the signed-in operator.
/// </summary>
/// <param name="Mode">One of <c>enabled</c>, <c>shadow</c>, <c>disabled</c>.</param>
/// <param name="Reason">Why the switch was set, 1–2000 characters when present.</param>
public sealed record HealingSystemSwitchRequest(string? Mode, string? Reason);

/// <summary>The installed provider adapter.</summary>
internal sealed record AiProviderResponse(string? Name, string Kind);

/// <summary>One model staff may choose and the micro-credit one attempt of it holds.</summary>
internal sealed record AiModelResponse(string Id, long ReserveMicro);

/// <summary>The installed model catalog; the version is null and the list empty when none is configured.</summary>
internal sealed record AiCatalogResponse(string? Version, IReadOnlyList<AiModelResponse> Models);

/// <summary>The published model group; a secret shows only whether it is set and since when.</summary>
internal sealed record AiModelSettingsResponse(
    string Etag,
    SettingsRevisionHead Revision,
    JsonElement Fields,
    IReadOnlyDictionary<string, SettingsSecretStatus> Secrets);

/// <summary>The daily ceiling in force; a null amount means none is set.</summary>
internal sealed record AiDailyCapResponse(string Etag, SettingsRevisionHead Revision, long? DailyCapMicro, string Units);

/// <summary>The platform switch row; only the tag and version when it was never set.</summary>
internal sealed record AiSwitchResponse(
    string Etag, string? Mode, string? Reason, DateTimeOffset? At, int Version);

/// <summary>What the signed-in operator may do here.</summary>
internal sealed record AiPermissionsResponse(bool CanPublish, bool CanRaiseCap, bool CanSetSwitch);

/// <summary>The AI group as one read.</summary>
internal sealed record AiSettingsResponse(
    AiProviderResponse Provider,
    AiCatalogResponse Catalog,
    AiModelSettingsResponse Settings,
    AiDailyCapResponse DailyCap,
    AiSwitchResponse SystemSwitch,
    AiPermissionsResponse Permissions);
