using Evidgate.Modules.Evidence.Application.Artifacts;

namespace Evidgate.Modules.Evidence.Infrastructure.Persistence;

/// <summary>
/// The statements of the run's file list: one keyset page of its artifacts in every state, newest first, with the
/// sensitivity and gating rule of <see cref="ArtifactReadModel"/>.
/// </summary>
/// <remarks>
/// <c>artifact_run_page_idx</c> serves the pages over the whole run and <c>artifact_run_attempt_page_idx</c> the pages
/// of one attempt, both in order, so a page reads its own rows. No statement selects a checksum or an object key.
/// </remarks>
internal static class RunArtifactListSql
{
    private const string Select = $"""
        select a.id,
               a.kind,
               a.media_type,
               a.state,
               a.scan_state,
               a.execution_key,
               a.attempt_no,
               a.created_at,
               {ArtifactReadModel.EffectiveSensitivity} as effective_sensitivity,
               gated.content_gated,
               case when gated.content_gated then null else a.bytes end as bytes
        {ArtifactReadModel.Source}
         where a.run_id = @run_id
        """;

    private const string OfAttempt = """

           and a.execution_key = @execution_key
           and a.attempt_no = @attempt_no
        """;

    private const string After = """

           and (a.created_at, a.id) < (@cursor_created_at, @cursor_id)
        """;

    private const string Page = """

         order by a.created_at desc, a.id desc
         limit @limit
        """;

    private const string First = Select + Page;

    private const string Next = Select + After + Page;

    private const string FirstOfAttempt = Select + OfAttempt + Page;

    private const string NextOfAttempt = Select + OfAttempt + After + Page;

    /// <summary>The statement of the first or a later page, over the whole run or one attempt of it.</summary>
    internal static string For(bool ofAttempt, bool firstPage) => (ofAttempt, firstPage) switch
    {
        (false, true) => First,
        (false, false) => Next,
        (true, true) => FirstOfAttempt,
        (true, false) => NextOfAttempt,
    };
}
