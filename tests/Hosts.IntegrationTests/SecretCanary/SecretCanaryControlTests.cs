using Npgsql;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace Hosts.IntegrationTests.SecretCanary;

/// <summary>
/// Positive controls: the scan must find a marker put on each surface, and every class must show proof that its
/// plant happened. Without these, an empty result of the leak tests could mean "nothing leaked" or "nothing was looked at".
/// </summary>
[Trait("Category", "Docker")]
public sealed class SecretCanaryControlTests(PostgresFixture postgres)
{

    [Fact]
    public async Task The_database_scan_finds_a_marker_in_a_text_jsonb_bytea_and_array_column()
    {
        var world = await CanaryWorldHolder.GetAsync(postgres);
        var marker = Canary.New("control", "row");
        // An empty scratch database: a table created in the shared world would race the leak scan's catalog read.
        var scratch = "canary_control_" + Guid.NewGuid().ToString("N")[..8];
        await world.ExecuteAsync($"create database {scratch}");
        var connection = new NpgsqlConnectionStringBuilder(world.SuperuserConnectionString) { Database = scratch }.ConnectionString;
        try
        {
            await ExecuteInAsync(connection, "create table public.canary_control (t text, j jsonb, b bytea, a text[], ba bytea[])");
            await ExecuteInAsync(connection, "insert into public.canary_control (t) values (@v)", "prefix " + marker.Value.ToUpperInvariant());
            await ExecuteInAsync(connection, "insert into public.canary_control (j) values (@v::jsonb)", "{\"k\":[\"" + marker.Value + "\"]}");
            await ExecuteInAsync(connection, "insert into public.canary_control (b) values (convert_to(@v, 'UTF8'))", "x" + marker.Value);
            await ExecuteInAsync(connection, "insert into public.canary_control (a) values (array[@v])", marker.Value);
            await ExecuteInAsync(connection, "insert into public.canary_control (ba) values (array[convert_to(@v, 'UTF8')])", marker.Value);

            var (hits, _) = await CanaryScan.ScanAsync(connection, [marker], CanaryWorld.Token);

            var columns = hits.Select(hit => hit.Location).ToList();
            foreach (var column in new[] { "t", "j", "b", "a", "ba" })
            {
                columns.ShouldContain($"public.canary_control.{column}", $"column {column}");
            }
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
        var world = await CanaryWorldHolder.GetAsync(postgres);
        var marker = Canary.New("control", "signals");
        var factory = world.Host.Services.GetRequiredService<ILoggerFactory>();
#pragma warning disable CA1848, CA1873 // a one-off control line; the template is the thing under test
        factory.CreateLogger("canary.control").LogInformation("control line {Marker}", marker.Value);
#pragma warning restore CA1848, CA1873
        using var source = new ActivitySource("canary.control");
        using (var span = source.StartActivity("control span"))
        {
            span.ShouldNotBeNull("the span listener must sample every source");
            span.SetTag("control.marker", marker.Value);
        }

        using var meter = new Meter("canary.control");
        meter.CreateCounter<long>("canary_control_total").Add(1, new KeyValuePair<string, object?>("marker", marker.Value));

        CanaryScan.FindInTexts(world.Logs.Entries.SelectMany(entry => entry.Texts), [marker]).ShouldNotBeEmpty("log");
        CanaryScan.FindInTexts(world.Signals.SpanTexts, [marker]).ShouldNotBeEmpty("span tag");
        CanaryScan.FindInTexts(world.Signals.MetricTexts, [marker]).ShouldNotBeEmpty("metric tag");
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

        if (gaps.Count > 0)
        {
            gaps.AddRange(world.Ledger.Replies.Where(reply => (int)reply.Status >= 400).Take(14)
                .Select(reply => $"answer {reply.Label} {(int)reply.Status}: {reply.Body[..Math.Min(reply.Body.Length, 220)]}"));
            gaps.AddRange(world.Ledger.HostErrors.Take(8).Select(line => "host error: " + line));
        }

        gaps.ShouldBeEmpty();
        world.Ledger.Canaries.Count(canary => canary.Class != "env").ShouldBeGreaterThanOrEqualTo(CanaryClasses.Required.Length);
    }
}
