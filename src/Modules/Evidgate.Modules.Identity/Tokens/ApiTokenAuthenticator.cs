using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Identity.Tokens;

/// <summary>
/// The <c>Bearer evg_</c> credential of tenant routes. The host asks for a refusal and then for a caller; the
/// verdict is memoized so a request costs one verification.
/// </summary>
internal sealed class ApiTokenAuthenticator(IHttpContextAccessor accessor, ApiTokenVerifier verifier)
    : ICallerAuthenticator, ICallerRefusalAuthenticator
{
    private const string Scheme = "Bearer ";

    private static readonly object VerdictKey = new();

    /// <inheritdoc />
    public async ValueTask<AuthenticatedCaller?> AuthenticateAsync(
        ICallerRequest request,
        CancellationToken cancellationToken) =>
        (await VerdictAsync(request, cancellationToken).ConfigureAwait(false))?.Caller;

    /// <inheritdoc />
    public async ValueTask<Error?> RefuseAsync(ICallerRequest request, CancellationToken cancellationToken) =>
        (await VerdictAsync(request, cancellationToken).ConfigureAwait(false))?.Refusal;

    private async ValueTask<ApiTokenVerdict?> VerdictAsync(ICallerRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var header = request.Header("Authorization");
        if (header is null
            || !header.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)
            || header[Scheme.Length..].Trim() is var token && !ApiTokenFormat.IsApiToken(token)
            || accessor.HttpContext is not { } http)
        {
            return null;
        }

        if (http.Items.TryGetValue(VerdictKey, out var memo))
        {
            return (ApiTokenVerdict?)memo;
        }

        var verdict = await verifier.VerifyAsync(token, Route(http), cancellationToken).ConfigureAwait(false);
        http.Items[VerdictKey] = verdict;

        return verdict;
    }

    private static ApiTokenRoute Route(HttpContext http) => new(
        HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method),
        http.GetEndpoint()?.Metadata.GetMetadata<ApiTokenRouteMetadata>()?.Open,
        http.Request.RouteValues.TryGetValue("o", out var org) ? org?.ToString() : null,
        http.Request.RouteValues.TryGetValue("p", out var project) ? project?.ToString() : null,
        http.GetEndpoint()?.Metadata.GetMetadata<ApiTokenWriteMetadata>() is not null);
}
