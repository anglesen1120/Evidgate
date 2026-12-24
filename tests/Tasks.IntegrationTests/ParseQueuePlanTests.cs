using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;
using Shouldly;
using Xunit;

namespace Tasks.IntegrationTests;

/// <summary>The parse claim's plan on a 100 000-row org backlog, and its two instruments.</summary>
public sealed partial class ParseQueueClaimTests
{
    /// <summary>Shared buffer accesses the fair claim may spend on the seeded shape; a scan of the backlog is far above.</summary>
    private const long BufferCeiling = 1500;
    private const string BuffersMarker = "Buffers: shared ";

    // A claim may run before autovacuum has looked at a burst of rows, so the plan must not depend on statistics
    // or on the visibility map. Autovacuum is off so that each case is the state it names on every run.
    [Theory]
    [InlineData("")]
    [InlineData("analyze public.task")]
    [InlineData("vacuum (analyze) public.task")]
    public async Task Claim_Plan_OnHundredThousandWaitingRows_UsesTheParseIndexesWithinTheBufferCeiling(string upkeep)
    {
        var database = await _fixture.CreateDatabaseAsync();
        var bigOrg = Guid.CreateVersion7();

        await using var ownerConnection = new NpgsqlConnection(_fixture.OwnerConnectionString(database));
        await ownerConnection.OpenAsync(Token);
        await TaskSql.ExecuteAsync(ownerConnection, "alter table public.task set (autovacuum_enabled = false)");

        var big = await TaskSql.ExecuteAsync(
            ownerConnection,
            """
            insert into public.task
              (id, org_id, queue, task_type, payload, idempotency_key, state, attempts, max_attempts, available_at)
            select gen_random_uuid(), @big_org, 'parse', @task_type, '{}'::jsonb, 'bulk-big-' || g, 'queued', 0, 8,
                   now() - interval '1 hour' + g * interval '1 millisecond'
              from generate_series(1, 100000) as g
            """,
            ("big_org", bigOrg),
            ("task_type", ParseType));
        big.ShouldBe(100_000);

        var small = await TaskSql.ExecuteAsync(
            ownerConnection,
            """
            insert into public.task
              (id, org_id, queue, task_type, payload, idempotency_key, state, attempts, max_attempts, available_at)
            select gen_random_uuid(), gen_random_uuid(), 'parse', @task_type, '{}'::jsonb, 'bulk-small-' || g, 'queued', 0, 8,
                   now() - interval '2 hours' + g * interval '1 millisecond'
              from generate_series(1, 50) as g
            """,
            ("task_type", ParseType));
        small.ShouldBe(50);

        // Another queue's open rows of the same org must cost the parse claim nothing.
        var otherQueue = await TaskSql.ExecuteAsync(
            ownerConnection,
            """
            insert into public.task
              (id, org_id, queue, task_type, payload, idempotency_key, state, attempts, max_attempts, available_at)
            select gen_random_uuid(), @big_org, 'default', @task_type, '{}'::jsonb, 'bulk-other-' || g, 'queued', 0, 8,
                   now() - interval '1 hour'
              from generate_series(1, 100000) as g
            """,
            ("big_org", bigOrg),
            ("task_type", ParseType));
        otherQueue.ShouldBe(100_000);

        if (upkeep.Length > 0)
        {
            await TaskSql.ExecuteAsync(ownerConnection, upkeep);
        }

        await using var workerConnection = new NpgsqlConnection(_fixture.WorkerConnectionString(database));
        await workerConnection.OpenAsync(Token);

        var fair = await ExplainAsync(workerConnection, ParseQueueSql.FairClaim);
        var batch = await ExplainAsync(workerConnection, TaskQueueSql.ClaimBatch);

        _output.WriteLine("before (ClaimBatch, develop shape):");
        _output.WriteLine(batch.Text);
        _output.WriteLine("after (ParseQueueSql.FairClaim):");
        _output.WriteLine(fair.Text);

        fair.Text.ShouldContain("task_parse_waiting_idx");
        fair.Text.ShouldContain("task_parse_served_idx");
        fair.Text.ShouldNotContain("Seq Scan");
        // Indexes that are not limited to parse rows would make the claim walk other queues' open rows.
        fair.Text.ShouldNotContain("task_open_org_idx");
        fair.Text.ShouldNotContain("task_claim");
        fair.Buffers.ShouldBeLessThanOrEqualTo(
            BufferCeiling,
            $"the fair claim spent {fair.Buffers} shared buffer accesses");

        // Printed for comparison only; without statistics the batch claim sorts the whole queue.
        if (upkeep.Length > 0)
        {
            batch.Text.ShouldContain("task_claim_idx");
        }
    }

    [Fact]
    public async Task ParseClaim_RecordsWaitHistogram_AndSlotsGaugeReturnsToZero()
    {
        var database = await _fixture.CreateDatabaseAsync();
        var owner = _fixture.OwnerConnectionString(database);
        var org = Guid.CreateVersion7();
        await SeedRowsAsync(owner, ParseQueueSettings.QueueName, org, 3, "metric", DateTime.UtcNow.AddSeconds(-45));

        await using var host = TasksTestHost.Start(
            _fixture,
            database,
            services: services => services.AddSingleton(new ParseQueueSettings(1)));
        using var collector = new ParseMetricCollector();

        var claimed = await host.Claimer.ClaimAsync(ParseQueueSettings.QueueName, ParseTypes, batchSize: 50, Token);
        claimed.Count.ShouldBe(1);

        var waits = collector.Waits;
        waits.Length.ShouldBe(1, "one row claimed, one wait recorded");
        waits[0].ShouldBeGreaterThanOrEqualTo(40, "the row was due about 45 s ago");
        waits[0].ShouldBeLessThan(120);

        // Free the claimed row so the consumer can run one attempt slowly while the gauge is sampled.
        await TaskSql.ExecuteAsync(
            owner,
            "update public.task set locked_until = now() - interval '1 second' where id = @id",
            ("id", claimed[0].Id));
        host.Recorder.Delay = TimeSpan.FromMilliseconds(400);

        var poll = host.Consumer.PollOnceAsync(ParseQueueSettings.QueueName, Token);
        var during = await collector.WaitForSlotsAsync(values => values.Contains(1L), Token);
        during.ShouldContain(1L);
        (await poll).ShouldBe(1);

        var after = await collector.WaitForSlotsAsync(
            values => values.Length > 0 && values[^1] == 0L,
            Token);
        after[^1].ShouldBe(0L);
    }

    private static async Task<(string Text, long Buffers)> ExplainAsync(NpgsqlConnection connection, string sql)
    {
        await using var transaction = await connection.BeginTransactionAsync(Token);
        await using var command = new NpgsqlCommand($"explain (analyze, buffers) {sql}", connection, transaction);

        command.Parameters.Add(new NpgsqlParameter("task_types", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = ParseTypes,
        });
        command.Parameters.Add(new NpgsqlParameter("visibility_timeout", 300));

        if (string.Equals(sql, ParseQueueSql.FairClaim, StringComparison.Ordinal))
        {
            command.Parameters.Add(new NpgsqlParameter("per_org_cap", 2));
        }
        else
        {
            command.Parameters.Add(new NpgsqlParameter("queue", ParseQueueSettings.QueueName));
            command.Parameters.Add(new NpgsqlParameter("batch_size", 50));
        }

        var text = new StringBuilder();
        long? buffers = null;

        await using (var reader = await command.ExecuteReaderAsync(Token))
        {
            while (await reader.ReadAsync(Token))
            {
                var line = reader.GetString(0);
                text.AppendLine(line);

                // The top node's line comes first and already includes every child node.
                if (buffers is null && line.Contains(BuffersMarker, StringComparison.Ordinal))
                {
                    buffers = SharedBuffers(line);
                }
            }
        }

        await transaction.RollbackAsync(Token);
        return (text.ToString(), buffers.ShouldNotBeNull("explain reports no buffers"));
    }

    /// <summary>Shared hit and read buffers a plan line reports; dirtied and written are already counted by hit.</summary>
    private static long SharedBuffers(string line)
    {
        // "shared hit=1 read=2 dirtied=3, temp read=4": counters are space-separated, pools comma-separated.
        var start = line.IndexOf(BuffersMarker, StringComparison.Ordinal) + BuffersMarker.Length;
        var total = 0L;
        foreach (var part in line[start..].Split(',')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=', StringComparison.Ordinal);
            if (equals < 0)
            {
                continue;
            }

            var name = part[..equals];
            if (name is "hit" or "read"
                && long.TryParse(part[(equals + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            {
                total += value;
            }
        }

        return total;
    }

    /// <summary>Collects the parse-wait histogram and the slots gauge through the MeterListener surface the OTel pipeline uses.</summary>
    private sealed class ParseMetricCollector : IDisposable
    {
        private readonly MeterListener _listener;
        private readonly List<double> _waits = [];
        private readonly List<long> _slots = [];

        internal ParseMetricCollector()
        {
            _listener = new MeterListener
            {
                InstrumentPublished = (instrument, publisher) =>
                {
                    if (instrument.Meter.Name == TaskQueueMetrics.MeterName
                        && instrument.Name is TaskQueueMetrics.ParseWaitHistogramName or TaskQueueMetrics.ParseSlotsInUseGaugeName)
                    {
                        publisher.EnableMeasurementEvents(instrument);
                    }
                },
            };
            _listener.SetMeasurementEventCallback<double>((instrument, measurement, _, _) =>
            {
                if (instrument.Name == TaskQueueMetrics.ParseWaitHistogramName)
                {
                    lock (_waits)
                    {
                        _waits.Add(measurement);
                    }
                }
            });
            _listener.SetMeasurementEventCallback<long>((instrument, measurement, _, _) =>
            {
                if (instrument.Name == TaskQueueMetrics.ParseSlotsInUseGaugeName)
                {
                    lock (_slots)
                    {
                        _slots.Add(measurement);
                    }
                }
            });
            _listener.Start();
        }

        internal double[] Waits
        {
            get
            {
                lock (_waits)
                {
                    return [.. _waits];
                }
            }
        }

        internal async Task<long[]> WaitForSlotsAsync(Func<long[], bool> predicate, CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));

            while (true)
            {
                lock (_slots)
                {
                    _slots.Clear();
                }

                _listener.RecordObservableInstruments();

                long[] values;
                lock (_slots)
                {
                    values = [.. _slots];
                }

                if (predicate(values))
                {
                    return values;
                }

                await Task.Delay(10, timeout.Token);
            }
        }

        public void Dispose() => _listener.Dispose();
    }
}
