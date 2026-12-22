using System.Collections.Concurrent;
using Evidgate.BuildingBlocks.Persistence.Tenancy;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// The real <see cref="NpgsqlTenantScopeFactory"/> that remembers every tenant transaction it was asked to
/// open: "this refused request opened no tenant transaction" is asserted on the count, not inferred.
/// </summary>
internal sealed class CountingTenantScopeFactory(NpgsqlTenantScopeFactory inner) : ITenantScopeFactory
{
    private readonly ConcurrentQueue<Guid> _opened = new();

    /// <summary>How many scopes have been requested so far.</summary>
    internal int Opens => _opened.Count;

    /// <inheritdoc />
    public ITenantScope? Current => inner.Current;

    /// <inheritdoc />
    public ITenantScope Require() => inner.Require();

    /// <summary>
    /// Opens through the real factory and counts the attempt. Deliberately not <c>async</c>: the inner factory
    /// publishes the ambient scope with an <see cref="AsyncLocal{T}"/> write that must reach the caller's flow.
    /// </summary>
    public Task<ITenantScope> BeginAsync(
        Guid orgId,
        Guid? projectId = null,
        bool readOnlyTransaction = false,
        CancellationToken cancellationToken = default)
    {
        _opened.Enqueue(orgId);

        return inner.BeginAsync(orgId, projectId, readOnlyTransaction, cancellationToken);
    }
}
