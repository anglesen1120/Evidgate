using System.Text.Json;
using Evidgate.Api.Endpoints;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Identity.Operators;

namespace Evidgate.Api.OperatorIngress;

/// <summary>
/// The operator command that cuts off every agent identity of one organization. It is a named platform command, so
/// any signed-in operator may send it and the database checks the sign-in age and records both audit rows.
/// Excluded from the served OpenAPI document.
/// </summary>
internal static class ServiceIdentityOperatorRoutes
{
    /// <summary>Maps the service identity routes on the operator ingress.</summary>
    internal static void MapServiceIdentityOperatorEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var writes = app.MapGroup("/internal/operator")
            .ExcludeFromDescription()
            .RequireOperatorStaffCommand()
            .AddEndpointFilter<ResultEndpointFilter>();
        writes.MapPost($"/orgs/{{{SupportOperatorRoutes.OrgParameter}:guid}}/service-identities/revoke-all", RevokeAllAsync)
            .WithMetadata(new RequestBodyLimitMetadata(OperatorRequests.MaxBodyBytes, SchemaKey: null, HandlerOwned: false));
    }

    private static async Task<Result<ServiceIdentityRevokeAllResponse>> RevokeAllAsync(
        Guid o, HttpContext context, ServiceIdentityRevokeAll revokeAll)
    {
        if (await OperatorRequests.BodyAsync(context).ConfigureAwait(false) is not { ValueKind: JsonValueKind.Object } body
            || ReasonOf(body) is not { } reason)
        {
            return Result.Failure<ServiceIdentityRevokeAllResponse>(OperatorRequests.InvalidBody(
                "the request body must be a JSON object with \"reason\""));
        }

        var revoked = await revokeAll
            .RevokeAllAsync(context, o, reason, context.RequestAborted)
            .ConfigureAwait(false);
        return revoked.IsSuccess
            ? Result.Success(new ServiceIdentityRevokeAllResponse(revoked.Value))
            : Result.Failure<ServiceIdentityRevokeAllResponse>(revoked.Error!);
    }

    // The body is the reason alone.
    private static string? ReasonOf(JsonElement body) =>
        body.GetPropertyCount() == 1 && body.TryGetProperty("reason", out var property)
            ? OperatorRequests.ReasonOf(property)
            : null;
}

/// <summary>The number of agent identities the command revoked; 0 when none was live.</summary>
internal sealed record ServiceIdentityRevokeAllResponse(int Revoked);
