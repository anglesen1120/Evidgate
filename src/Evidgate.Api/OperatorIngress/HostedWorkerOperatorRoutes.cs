using System.Text.Json;
using Evidgate.Api.Endpoints;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Identity.Operators;

namespace Evidgate.Api.OperatorIngress;

/// <summary>
/// The operator's management of Evidgate's own hosted workers. Workers belong to the platform, so any signed-in
/// operator with a recent sign-in may manage them; the database checks that and records each change. Excluded from
/// the served OpenAPI document.
/// </summary>
internal static class HostedWorkerOperatorRoutes
{
    private const string Workers = "/hosted-workers";

    private const int MaxNameLength = 120;

    private const int MaxValidHours = 8760;

    /// <summary>Maps the hosted worker routes on the operator ingress.</summary>
    internal static void MapHostedWorkerOperatorEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var reads = app.MapGroup("/internal/operator")
            .ExcludeFromDescription()
            .RequireOperatorAccess(OperatorAccess.Session)
            .AddEndpointFilter<ResultEndpointFilter>();
        reads.MapGet(Workers, ListAsync);

        var writes = app.MapGroup("/internal/operator")
            .ExcludeFromDescription()
            .RequireOperatorStaffCommand()
            .AddEndpointFilter<ResultEndpointFilter>();
        writes.MapPost(Workers, CreateAsync)
            .WithMetadata(new RequestBodyLimitMetadata(OperatorRequests.MaxBodyBytes, SchemaKey: null, HandlerOwned: false));
        writes.MapPost(Workers + "/{id:guid}/revoke", RevokeAsync).WithoutRequestBody();
    }

    private static async Task<Result<HostedWorkerPage>> ListAsync(
        HttpContext context, HostedWorkerAdministration workers)
    {
        var listed = await workers.ListAsync(context, context.RequestAborted).ConfigureAwait(false);
        return listed.IsSuccess
            ? Result.Success(new HostedWorkerPage(listed.Value))
            : Result.Failure<HostedWorkerPage>(listed.Error!);
    }

    private static async Task<Result<HostedWorkerCreated>> CreateAsync(
        HttpContext context, HostedWorkerAdministration workers)
    {
        // The answer carries the only copy of the private key.
        context.Response.Headers.CacheControl = "no-store";

        if (await OperatorRequests.BodyAsync(context).ConfigureAwait(false) is not { ValueKind: JsonValueKind.Object } body
            || TermsOf(body) is not { } terms)
        {
            return Result.Failure<HostedWorkerCreated>(OperatorRequests.InvalidBody(
                "the request body must be a JSON object with \"name\" and \"valid_hours\" (1 to 8760)"));
        }

        return await workers
            .CreateAsync(context, terms.Name, terms.ValidHours, context.RequestAborted)
            .ConfigureAwait(false);
    }

    private static async Task<Result<HostedWorkerRevokeResponse>> RevokeAsync(
        Guid id, HttpContext context, HostedWorkerAdministration workers)
    {
        var revoked = await workers.RevokeAsync(context, id, context.RequestAborted).ConfigureAwait(false);
        return revoked.IsSuccess
            ? Result.Success(new HostedWorkerRevokeResponse(revoked.Value))
            : Result.Failure<HostedWorkerRevokeResponse>(revoked.Error!);
    }

    // The name is 1–120 characters after trimming, with no control or format characters.
    private static (string Name, int ValidHours)? TermsOf(JsonElement body)
    {
        if (body.GetPropertyCount() != 2
            || !body.TryGetProperty("name", out var name)
            || name.ValueKind != JsonValueKind.String
            || !body.TryGetProperty("valid_hours", out var hours)
            || hours.ValueKind != JsonValueKind.Number
            || !hours.TryGetInt32(out var validHours)
            || validHours is < 1 or > MaxValidHours)
        {
            return null;
        }

        var text = name.GetString()?.Trim();
        return text is { Length: > 0 } && text.EnumerateRunes().Count() <= MaxNameLength
            && UnicodeCleanliness.IsClean(text)
                ? (text, validHours)
                : null;
    }
}

/// <summary>Every worker, newest first (the database answers at most 200).</summary>
internal sealed record HostedWorkerPage(IReadOnlyList<HostedWorkerView> Items);

/// <summary>The worker the command revoked.</summary>
internal sealed record HostedWorkerRevokeResponse(Guid Id);
