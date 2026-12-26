using System.Diagnostics;
using System.Diagnostics.Metrics;
using Evidgate.Testing;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shouldly;
using Xunit;

namespace Hosts.IntegrationTests.SecretCanary;

/// <summary>
/// Positive controls: the scan must find a marker put on each surface, and every class must show proof that its
/// plant happened. Without these, an empty result of the leak tests could mean "nothing leaked" or "nothing was looked at".
/// </summary>
[Trait("Category", "Docker")]
[Collection(SecretCanaryCollection.Name)]
public sealed class SecretCanaryControlTests(PostgresFixture postgres)
{

    [Fact]
    public async Task The_database_scan_finds_a_marker_in_a_text_jsonb_bytea_and_array_column()
    {
        var marker = Canary.New("control", "row");
        await WithScratchDatabaseAsync(async connection =>
        {
            await ExecuteInAsync(connection, "create table public.canary_control (t text, j jsonb, b bytea, a text[], ba bytea[])");
            await ExecuteInAsync(connection, "insert into public.canary_control (t) values (@v)", "prefix " + marker.Value.ToUpperInvariant());
            await ExecuteInAsync(connection, "insert into public.canary_control (j) values (@v::jsonb)", "{\"k\":[\"" + marker.Value + "\"]}");
            await ExecuteInAsync(connection, "insert into public.canary_control (b) values (convert_to(@v, 'UTF8'))", "x" + marker.Value);
            await ExecuteInAsync(connection, "insert into public.canary_control (a) values (array[@v])", marker.Value);
            await ExecuteInAsync(connection, "insert into public.canary_control (ba) values (array[convert_to(@v, 'UTF8')])", marker.Value);

            var (hits, _) = await CanaryScan.ScanAsync(connection, [marker], CanaryWorld.Token);

            var columns = hits.Select(hit => hit.Location).ToList();
            foreach (var column in ControlColumns)
            {
                columns.ShouldContain($"public.canary_control.{column}", $"column {column}");
            }
        });
    }

    private static readonly string[] ControlColumns = ["t", "j", "b", "a", "ba"];

    // An empty scratch database: a table created in the shared world would race the leak scan's catalog read.
    private async Task WithScratchDatabaseAsync(Func<string, Task> body)
    {
        var world = await CanaryWorldHolder.GetAsync(postgres);
        var scratch = "canary_control_" + Guid.NewGuid().ToString("N")[..8];
        await world.ExecuteAsync($"create database {scratch}");
        var connection = new NpgsqlConnectionStringBuilder(world.SuperuserConnectionString) { Database = scratch }.ConnectionString;
        try
        {
            await body(connection);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await world.ExecuteAsync($"drop database if exists {scratch} with (force)");
        }
    }

    private static async Task ExecuteInAsync(string connectionString, string sql, string? value = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(CanaryWorld.Token);
        await using var command = new NpgsqlCommand(sql, connection);
        if (value is not null)
        {
            command.Parameters.AddWithValue("v", value);
        }

        await command.ExecuteNonQueryAsync(CanaryWorld.Token);
    }

    [Fact]
    public async Task The_text_scan_finds_a_marker_in_a_log_line_a_span_tag_and_a_metric_tag()
    {
        // Own capture, own listeners: the world's were stopped before any test read, so none stays live beside other tests.
        var marker = Canary.New("control", "signals");
        using var logs = new CapturingLoggerProvider();
        using var signals = new CanarySignals();
        using (var factory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs)))
        {
#pragma warning disable CA1848, CA1873 // a one-off control line; the template is the thing under test
            factory.CreateLogger("canary.control").LogInformation("control line {Marker}", marker.Value);
#pragma warning restore CA1848, CA1873
        }

        using var source = new ActivitySource("canary.control");
        using (var span = source.StartActivity("control span"))
        {
            span.ShouldNotBeNull("the span listener must sample every source");
            span.SetTag("control.marker", marker.Value);
        }

        using var meter = new Meter("canary.control");
        meter.CreateCounter<long>("canary_control_total").Add(1, new KeyValuePair<string, object?>("marker", marker.Value));
        signals.Stop();

        CanaryScan.FindInTexts(logs.Entries.SelectMany(entry => entry.Texts), [marker]).ShouldNotBeEmpty("log");
        CanaryScan.FindInTexts(signals.SpanTexts, [marker]).ShouldNotBeEmpty("span tag");
        CanaryScan.FindInTexts(signals.MetricTexts, [marker]).ShouldNotBeEmpty("metric tag");
        await Task.CompletedTask;
    }

    [Fact]
    public async Task The_scan_finds_the_secret_half_of_a_token_that_was_planted_alone()
    {
        var full = "egt_" + Guid.NewGuid().ToString("N")[..12] + "_" + Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var half = CanaryWorld.SecretHalf(full) ?? throw new InvalidOperationException("the synthetic token has no half");
        var canary = Canary.Of("control", "half", half.Text);

        await WithScratchDatabaseAsync(async connection =>
        {
            await ExecuteInAsync(connection, "create table public.canary_control (b bytea)");
            await ExecuteInAsync(connection, "insert into public.canary_control (b) values (convert_to(@v, 'UTF8'))", half.Text);
            var (hits, _) = await CanaryScan.ScanAsync(connection, [canary], CanaryWorld.Token);

            hits.Select(hit => hit.Location).ShouldContain("public.canary_control.b", "the half alone, in a bytea column");
        });

        using var logs = new CapturingLoggerProvider();
        using (var factory = LoggerFactory.Create(builder => builder.AddProvider(logs)))
        {
#pragma warning disable CA1848, CA1873 // a one-off control line
            factory.CreateLogger("canary.control").LogInformation("rejected secret part {Part}", half.Text);
#pragma warning restore CA1848, CA1873
        }

        CanaryScan.FindInTexts(logs.Entries.SelectMany(entry => entry.Texts), [canary]).ShouldNotBeEmpty("the half alone, in a log line");
        CanaryScan.FindInTexts([full], [canary]).ShouldNotBeEmpty("the half is a substring of the whole token");
    }

    [Fact]
    public async Task The_response_scan_finds_a_marker_in_a_body()
    {
        var marker = Canary.New("control", "body");
        var reply = new Reply("control", HttpMethod.Get, "/x", System.Net.HttpStatusCode.OK, "{\"k\":\"" + marker.Value + "\"}", string.Empty);

        CanaryScan.FindInTexts([reply.Body], [marker]).ShouldNotBeEmpty();
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Every_secret_class_proved_it_was_planted_or_names_why_it_was_not()
    {
        var world = await CanaryWorldHolder.GetAsync(postgres);
        var gaps = new List<string>(world.Ledger.Failures.Select(failure => "planter failed: " + failure));
        foreach (var secretClass in CanaryClasses.Required)
        {
            if (CanaryClasses.Unreachable.TryGetValue(secretClass, out var reason))
            {
                gaps.Add($"{secretClass} unreachable: {reason}");
            }
            else if (!world.Ledger.Proven.TryGetValue(secretClass, out var evidence) || evidence.StartsWith("NOT PLANTED", StringComparison.Ordinal))
            {
                gaps.Add($"{secretClass} not proven: {(world.Ledger.Proven.TryGetValue(secretClass, out var e) ? e : "no evidence recorded")}");
            }
        }

        // A 5xx answer or an error line of the host while planting is a defect, whatever else the plants proved.
        gaps.AddRange(world.Ledger.Replies.Where(reply => (int)reply.Status >= 500)
            .Select(reply => $"answer {reply.Label} {(int)reply.Status}: {reply.Body[..Math.Min(reply.Body.Length, 220)]}"));
        gaps.AddRange(world.Ledger.HostErrors.Select(line => "host error: " + line));
        if (gaps.Count > 0)
        {
            gaps.AddRange(world.Ledger.Replies.Where(reply => (int)reply.Status is >= 400 and < 500).Take(14)
                .Select(reply => $"answer {reply.Label} {(int)reply.Status}: {reply.Body[..Math.Min(reply.Body.Length, 220)]}"));
        }

        gaps.ShouldBeEmpty();
        world.Ledger.Canaries.Count(canary => canary.Class != "env").ShouldBeGreaterThanOrEqualTo(CanaryClasses.Required.Length);
    }
}
