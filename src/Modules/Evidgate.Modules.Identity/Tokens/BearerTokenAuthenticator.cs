using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Identity.Tokens;

/// <summary>What one signed machine token answers on one request: a caller, a refusal, or both.</summary>
internal sealed record BearerVerdict(AuthenticatedCaller? Caller, Error? Refusal);

/// <summary>
/// A <c>Bearer</c> signed machine token, judged once per request: authentication and refusal read the same
/// verdict. An API token is left to its own authenticator.
/// </summary>
internal abstract class BearerTokenAuthenticator(IHttpContextAccessor accessor)
    : ICallerAuthenticator, ICallerRefusalAuthenticator
{
    private const string Scheme = "Bearer ";

    private readonly object _verdictKey = new();

    /// <inheritdoc />
    public async ValueTask<AuthenticatedCaller?> AuthenticateAsync(
        ICallerRequest request,
        CancellationToken cancellationToken) =>
        (await VerdictAsync(request, cancellationToken).ConfigureAwait(false))?.Caller;

    /// <inheritdoc />
    public async ValueTask<Error?> RefuseAsync(ICallerRequest request, CancellationToken cancellationToken) =>
        (await VerdictAsync(request, cancellationToken).ConfigureAwait(false))?.Refusal;

    /// <summary>Null when the token is not of this authenticator's kind.</summary>
    protected abstract ValueTask<BearerVerdict?> JudgeAsync(
        string token, Endpoint? endpoint, CancellationToken cancellationToken);

    private async ValueTask<BearerVerdict?> VerdictAsync(ICallerRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var header = request.Header("Authorization");
        if (header is null
            || !header.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)
            || accessor.HttpContext is not { } http)
        {
            return null;
        }

        if (http.Items.TryGetValue(_verdictKey, out var memo))
        {
            return (BearerVerdict?)memo;
        }

        var token = header[Scheme.Length..].Trim();
        var verdict = ApiTokenFormat.IsApiToken(token)
            ? null
            : await JudgeAsync(token, http.GetEndpoint(), cancellationToken).ConfigureAwait(false);
        http.Items[_verdictKey] = verdict;

        return verdict;
    }
}
