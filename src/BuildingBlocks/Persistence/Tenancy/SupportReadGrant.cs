using Npgsql;

namespace Evidgate.BuildingBlocks.Persistence.Tenancy;

/// <summary>
/// One operator read admitted by a tenant-approved support grant. While it is published, the tenant scope of this
/// async flow opens on <see cref="DataSource"/> (the read-only operator role) with the grant's two settings, and its
/// commit writes the audit row first: the read and its record land together or the caller gets nothing.
/// </summary>
/// <param name="OperatorId">The signed-in platform operator.</param>
/// <param name="GrantId">The grant that admits the request; the database re-checks it on every statement.</param>
/// <param name="OrgId">The one organization the grant belongs to.</param>
/// <param name="Permission">The read permission the route requires and the grant carries.</param>
/// <param name="ObjectType">What the audit row names as read.</param>
/// <param name="RequestId">The request correlation id, when there is one.</param>
/// <param name="DataSource">The operator-role connection pool.</param>
public sealed record SupportReadGrant(
    Guid OperatorId,
    Guid GrantId,
    Guid OrgId,
    string Permission,
    string ObjectType,
    string? RequestId,
    NpgsqlDataSource DataSource);

/// <summary>The support grant of the current async flow, or null for every tenant request.</summary>
public interface ISupportReadAccessor
{
    /// <summary>The published grant, or null.</summary>
    SupportReadGrant? Current { get; }

    /// <summary>Publishes <paramref name="grant"/> to this async flow and everything it calls.</summary>
    void Publish(SupportReadGrant grant);
}

/// <inheritdoc />
public sealed class SupportReadAccessor : ISupportReadAccessor
{
    private readonly AsyncLocal<SupportReadGrant?> _current = new();

    /// <inheritdoc />
    public SupportReadGrant? Current => _current.Value;

    /// <inheritdoc />
    public void Publish(SupportReadGrant grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        _current.Value = grant;
    }
}

/// <summary>The grant was revoked, expired or disabled between the request's start and its commit.</summary>
public sealed class SupportGrantEndedException(Exception inner)
    : Exception("the support grant ended while the request was running", inner);
