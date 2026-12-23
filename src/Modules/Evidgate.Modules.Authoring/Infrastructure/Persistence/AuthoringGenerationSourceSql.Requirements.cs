namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>The requirement reads of a checklist generation: the head version at request time, the pinned versions at run time.</summary>
internal static partial class AuthoringGenerationSourceSql
{
    /// <summary>The live requirements among the named ids with their head version.</summary>
    internal const string RequirementHeads = """
        select r.id as RequirementId, r.title as Title, v.id as VersionId, v.body as Body
          from public.requirement r
          join public.requirement_version v
            on v.org_id = r.org_id and v.project_id = r.project_id and v.requirement_id = r.id
           and v.version_no = r.head_version_no
         where r.org_id = @org_id
           and r.project_id = @project_id
           and r.id = any(@ids)
           and r.deleted_at is null
        """;

    /// <summary>The pinned versions of a queued run under a live requirement; the body is immutable, the title is current.</summary>
    internal const string RequirementPins = """
        select r.id as RequirementId, r.title as Title, v.id as VersionId, v.body as Body
          from public.requirement r
          join public.requirement_version v
            on v.org_id = r.org_id and v.project_id = r.project_id and v.requirement_id = r.id
         where r.org_id = @org_id
           and r.project_id = @project_id
           and v.id = any(@ids)
           and r.deleted_at is null
        """;

    /// <summary>One requirement version as a checklist run reads it.</summary>
    internal sealed class RequirementRow
    {
        /// <summary>The requirement id.</summary>
        public Guid RequirementId { get; init; }

        /// <summary>The current requirement title.</summary>
        public string Title { get; init; } = string.Empty;

        /// <summary>The version id.</summary>
        public Guid VersionId { get; init; }

        /// <summary>The version body.</summary>
        public string Body { get; init; } = string.Empty;
    }
}
