namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>The read of the tracker bug a regression-case generation starts from.</summary>
internal static partial class AuthoringGenerationSourceSql
{
    /// <summary>One live tracker item of kind bug in the project, read live from the local mirror.</summary>
    internal const string Bug = """
        select i.title as Title, i.provider_key as ProviderKey
          from public.tracker_item i
         where i.org_id = @org_id
           and i.project_id = @project_id
           and i.id = @id
           and i.kind = 'bug'
           and i.removed_at is null
        """;

    /// <summary>One bug as a regression run reads it.</summary>
    internal sealed class BugRow
    {
        /// <summary>The title, or null when the mirror has none.</summary>
        public string? Title { get; init; }

        /// <summary>The provider key the upstream item is known by.</summary>
        public string ProviderKey { get; init; } = string.Empty;
    }
}
