using Npgsql;

namespace Isolation.Tests.RedTeam;

public partial class RedTeamFixture
{
    // The parser release the migrations ship; a report row may only name a release its org can see.
    private const string ListsParser = "junit-pytest";
    private const string ListsProducerKind = "pytest-junitxml";

    private async Task SeedListRunsAsync(NpgsqlConnection db, ListsSide side, CancellationToken cancellationToken)
    {
        for (var number = 1; number <= 2; number++)
        {
            // A live evaluation, so the evidence revision answers an evaluation id and a delivery has an event.
            await ExecuteAsync(
                db,
                """
                insert into public.evidence_revision
                    (id, org_id, run_id, revision_no, completeness, missing, outcome, event_watermark, manifest_hash)
                values (@revision, @org, @run, @number, 'complete', '{}', 'all_passed', 0, @hash);
                insert into public.evaluation
                    (id, org_id, run_id, evidence_revision, policy_revision_id, policy_hash, manifest_hash,
                     completeness, missing, outcome, decision, reasons, evaluator_version, mode, exceptions_hash,
                     exceptions_as_of)
                values (@evaluation, @org, @run, @number, @policy, @hash, @hash, 'complete', '{}', 'all_passed', 'PASS',
                    '{}', '1', 'live', @hash, now())
                """,
                cancellationToken,
                ("revision", side.Id($"revision-{number}")),
                ("evaluation", side.Id($"evaluation-{number}")),
                ("org", side.Org.Id),
                ("run", side.AttemptRunId),
                ("number", number),
                ("policy", side.Project.PolicyRevisionId),
                ("hash", "sha256:" + side.ExecutionKey(number))).ConfigureAwait(false);
        }

        for (var number = 1; number <= 2; number++)
        {
            var artifact = await SeedArtifactAsync(
                db, side.Org.Id, side.Project, "raw_report", "text/xml", ReportBytes, "ready", cancellationToken)
                .ConfigureAwait(false);
            await ExecuteAsync(
                db,
                """
                insert into public.raw_report
                    (id, org_id, run_id, artifact_id, producer_kind, parser_id, parser_version, outcome,
                     declared_tests, observed_tests)
                values (@id, @org, @run, @artifact, @kind, @parser, '1.0.0', 'mapped', 2, 2)
                """,
                cancellationToken,
                ("id", side.Id($"report-{number}")),
                ("org", side.Org.Id),
                ("run", side.FileRunId),
                ("artifact", artifact.Id),
                ("kind", ListsProducerKind),
                ("parser", ListsParser)).ConfigureAwait(false);

            if (number == 1)
            {
                await SeedListEventsAsync(db, side, $"junit-{artifact.Id:D}", cancellationToken).ConfigureAwait(false);
            }
        }
    }

    // The comparison pages the parse events of one report, so two cases give it a cursor.
    private static async Task SeedListEventsAsync(
        NpgsqlConnection db, ListsSide side, string producer, CancellationToken cancellationToken)
    {
        await ExecuteAsync(
            db,
            "insert into public.producer_slot (id, org_id, run_id, shard_index, producer_id) values (@id, @org, @run, 101, @producer)",
            cancellationToken,
            ("id", side.Id("slot")),
            ("org", side.Org.Id),
            ("run", side.FileRunId),
            ("producer", producer)).ConfigureAwait(false);

        for (var number = 1; number <= 2; number++)
        {
            await ExecuteAsync(
                db,
                """
                insert into public.event
                    (id, org_id, run_id, event_id, producer_id, sequence, execution_key, attempt_no, type, raw_status,
                     payload_hash)
                values (@id, @org, @run, @id, @producer, @number, @key, 1, 'test.finished', 'passed', 'sha256:' || @key)
                """,
                cancellationToken,
                ("id", side.Id($"event-{number}")),
                ("org", side.Org.Id),
                ("run", side.FileRunId),
                ("producer", producer),
                ("number", (long)number),
                ("key", side.ExecutionKey(number))).ConfigureAwait(false);
        }
    }
}
