namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>
/// The two statements of a stored result text. The row is written once, in the transaction that finishes its run,
/// and never changed; both statements name the organization and the project.
/// </summary>
internal static class AuthoringResultTextSql
{
    /// <summary>Stores the text of one running generation with the facts it was written from.</summary>
    internal const string Insert = """
        insert into public.authoring_result_text (id, org_id, project_id, output_kind, statements, facts)
        values (@id, @org_id, @project_id, @output_kind, cast(@statements as jsonb), cast(@facts as jsonb))
        """;

    /// <summary>The stored text of one generation.</summary>
    internal const string Find = """
        select t.statements::text as Statements, t.facts::text as Facts
          from public.authoring_result_text t
         where t.org_id = @org_id
           and t.project_id = @project_id
           and t.id = @id
        """;

    /// <summary>One stored text as it is read back.</summary>
    internal sealed class Row
    {
        /// <summary>The statements as JSON text.</summary>
        public string Statements { get; init; } = string.Empty;

        /// <summary>The fact records as JSON text.</summary>
        public string Facts { get; init; } = string.Empty;
    }
}
