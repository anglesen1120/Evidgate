using Evidgate.Api.Json;
using Evidgate.Api.OperatorIngress;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Operators;

namespace Evidgate.Api.Endpoints;

/// <summary>
/// The staff session routes: sign-in start and callback (anonymous entry), the session read and sign-out. The
/// ingress middleware has authenticated the cookie before the handlers run, and every route is off the served
/// OpenAPI document.
/// </summary>
internal static class OperatorSessionEndpoints
{
    /// <summary>Maps the operator session routes.</summary>
    internal static void MapOperatorSessionEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup(OperatorPaths.Prefix)
            .ExcludeFromDescription()
            .AddEndpointFilter<ResultEndpointFilter>();

        group.MapGet("/auth/start", StartAsync).AllowOperatorAnonymousEntry();
        group.MapGet("/auth/callback", CompleteAsync).AllowOperatorAnonymousEntry();
        group.MapGet("/session", GetSessionAsync).RequireOperatorAccess(OperatorAccess.Session);
        group.MapPost("/session/sign-out", SignOutAsync).RequireOperatorAccess(OperatorAccess.Session)
            .WithoutRequestBody();
    }

    private static Task<Result> StartAsync(HttpContext context, OperatorSignIn signIn) =>
        signIn.StartAsync(context, context.RequestAborted);

    private static Task<Result> CompleteAsync(HttpContext context, OperatorSignIn signIn) =>
        signIn.CompleteAsync(context, context.RequestAborted);

    private static Result<OperatorSessionView> GetSessionAsync(HttpContext context)
    {
        if (!context.Items.TryGetValue(OperatorIngressMiddleware.SessionItemKey, out var value)
            || value is not OperatorSession session)
        {
            return Result.Failure<OperatorSessionView>(new Error(
                ApiErrorCode.Unauthenticated, "sign in to the operator console", StatusCodes.Status401Unauthorized));
        }

        return Result.Success(new OperatorSessionView(
            session.OperatorId.ToString("D"), session.IdleExpiresAt, session.AbsoluteExpiresAt));
    }

    private static async Task<IResult> SignOutAsync(HttpContext context, OperatorSessions sessions)
    {
        var refusal = await sessions.SignOutAsync(context, context.RequestAborted).ConfigureAwait(false);
        return refusal is null ? Results.NoContent() : Result.Failure(refusal).ToHttpResult(context);
    }
}

/// <summary>The session body: the operator id and the two server-side deadlines, never the token.</summary>
public sealed record OperatorSessionView(string DisplayId, DateTimeOffset IdleExpiresAt, DateTimeOffset AbsoluteExpiresAt);
