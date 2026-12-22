using Evidgate.Modules.Identity.Operators;

namespace Evidgate.Api.OperatorIngress;

/// <summary>
/// Decides whether a request to the operator ingress may run its endpoint. The ingress middleware has already
/// checked the host and the endpoint's access class and, when the request carries a staff cookie, authenticated it.
/// </summary>
public interface IOperatorGate
{
    /// <summary>True when <paramref name="httpContext"/> may reach the endpoint it matched.</summary>
    ValueTask<bool> IsOperatorAsync(HttpContext httpContext);
}

/// <summary>
/// The real gate. It admits only the <see cref="OperatorAccess.Session"/> class, and only for a request the staff
/// session authenticated; every other class stays closed until a later change gives it its own grant. A host
/// that composes nothing else therefore cannot reach any tenant-scoped, billing or platform-command route.
/// Tests substitute their own <see cref="IOperatorGate"/>.
/// </summary>
internal sealed class StaffSessionOperatorGate : IOperatorGate
{
    /// <inheritdoc />
    public ValueTask<bool> IsOperatorAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var metadata = httpContext.GetEndpoint()?.Metadata.GetMetadata<OperatorAccessMetadata>();
        if (metadata is null)
        {
            return ValueTask.FromResult(false);
        }

        if (metadata.AnonymousEntry)
        {
            return ValueTask.FromResult(true);
        }

        var signedIn = httpContext.User.Identity is { IsAuthenticated: true, AuthenticationType: OperatorSessions.AuthenticationType };

        return ValueTask.FromResult(signedIn && metadata.Access == OperatorAccess.Session);
    }
}
