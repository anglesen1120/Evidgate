namespace Evidgate.Modules.Tenancy.Contracts;

/// <summary>The organization and first project a person gets by signing up.</summary>
public interface IPersonalWorkspaces
{
    /// <summary>
    /// Inserts both rows with neutral names on the open tenant transaction, whose organization is
    /// <paramref name="organizationId"/>. Membership, limits, audit and the commit are the caller's, as is reading
    /// <paramref name="magicLinkEnabled"/> before that transaction opens: the read takes its own connection.
    /// </summary>
    Task<PersonalWorkspace> CreateAsync(Guid organizationId, bool magicLinkEnabled, CancellationToken cancellationToken);
}

/// <summary>The ids of a workspace made by <see cref="IPersonalWorkspaces"/>.</summary>
public sealed record PersonalWorkspace(Guid OrganizationId, Guid ProjectId);
