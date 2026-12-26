using System.Security.Cryptography;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Tenancy.Contracts;
using Evidgate.Modules.Tenancy.Domain;
using Evidgate.Modules.Tenancy.Infrastructure.Persistence;

namespace Evidgate.Modules.Tenancy.Application;

/// <inheritdoc />
internal sealed class PersonalWorkspaces(
    ITenantDbContextFactory<TenancyDbContext> contexts,
    ITenantScopeAccessor scopes,
    IOrganizationSignInDefaults signInDefaults) : IPersonalWorkspaces
{
    // Never derived from the person: a workspace name is shown to everyone later invited into it.
    private const string OrganizationName = "Workspace";
    private const string ProjectName = "First project";
    private const string ProjectSlug = "first-project";

    /// <inheritdoc />
    public async Task<PersonalWorkspace> CreateAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        if (organizationId != scopes.Require().OrgId)
        {
            throw new InvalidOperationException("a workspace is created inside its own tenant transaction");
        }

        var magicLinkEnabled = await signInDefaults.MagicLinkEnabledAsync(cancellationToken).ConfigureAwait(false);
        var projectId = Guid.CreateVersion7();

        await using var context = contexts.Create();
        await context.Organizations.AddAsync(
            new Organization
            {
                Id = organizationId,
                Name = OrganizationName,
                Slug = "w-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(10)),
                MagicLinkEnabled = magicLinkEnabled,
            },
            cancellationToken).ConfigureAwait(false);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await context.Projects.AddAsync(
            new Project { Id = projectId, OrgId = organizationId, Name = ProjectName, Slug = ProjectSlug },
            cancellationToken).ConfigureAwait(false);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new PersonalWorkspace(organizationId, projectId);
    }
}
