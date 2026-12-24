using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The token and its secret half appear in no stored row, audit entry, log, trace, metric or error body.</summary>
public sealed partial class ReportShareTests
{
    [Fact]
    public async Task Share_SecretIsAbsentFromTableRow_AuditAndErrorBodies()
    {
        await using var world = await StartWorldAsync(fixture);
        var seed = await SeedReportAsync(world);
        var issued = await IssueAsync(world, seed.Report);
        issued.Status.ShouldBe(HttpStatusCode.Created, issued.ErrorMessage);
        var token = issued.Text("token")!;
        var secret = SecretOf(token);

        var row = await Scalar<string>(
            world,
            $"select row_to_json(s)::text from public.test_report_share s where org_id = '{world.Org:D}'");
        var audit = await Scalar<string>(
            world,
            $"""
            select json_agg(json_build_object('action', action, 'object', object_id, 'metadata', metadata))::text
              from public.audit_log where org_id = '{world.Org:D}' and action like 'authoring.report.share.%'
            """);
        row.ShouldNotContain(token);
        row.ShouldNotContain(secret);
        audit.ShouldNotContain(token);
        audit.ShouldNotContain(secret);

        var wrong = token[..^1] + (token[^1] == 'A' ? 'B' : 'A');
        var refused = await ReadSharedAsync(world.Client, wrong);
        refused.Status.ShouldBe(HttpStatusCode.NotFound);
        refused.Body.GetRawText().ShouldNotContain(token);
        refused.Body.GetRawText().ShouldNotContain(secret);
    }

    [Fact]
    public async Task Share_SecretIsAbsentFromLogsTracesAndMetrics()
    {
        using var logs = new CapturedTelemetry();
        var configuration = new Dictionary<string, string?>(TenancyApiFactory.Keys.Configuration, StringComparer.Ordinal)
        {
            ["Logging:LogLevel:Default"] = "Trace",
        };
        await using var world = await StartWorldAsync(
            fixture, configuration, services => services.AddLogging(logging => logging.AddProvider(logs)));
        var seed = await SeedReportAsync(world);
        var issued = await IssueAsync(world, seed.Report);
        issued.Status.ShouldBe(HttpStatusCode.Created, issued.ErrorMessage);
        var token = issued.Text("token")!;
        var secret = SecretOf(token);

        (await ReadSharedAsync(world.Client, token)).Status.ShouldBe(HttpStatusCode.OK);
        var wrong = token[..^1] + (token[^1] == 'A' ? 'B' : 'A');
        (await ReadSharedAsync(world.Client, wrong)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await ReadSharedAsync(world.Client, token + "x")).Status.ShouldBe(HttpStatusCode.NotFound);

        var captured = logs.Lines;
        var wrongSecret = SecretOf(wrong);
        // Positive controls: the capture saw this host's log lines and the read's own trace and duration metric.
        captured.ShouldContain(line => line.StartsWith("log ", StringComparison.Ordinal));
        foreach (var kind in new[] { "span ", "metric " })
        {
            captured.ShouldContain(line => line.StartsWith(kind, StringComparison.Ordinal)
                && line.Contains("ReadSharedTestReportQuery", StringComparison.Ordinal));
        }

        captured.ShouldNotContain(line => line.Contains(secret, StringComparison.Ordinal));
        captured.ShouldNotContain(line => line.Contains(wrongSecret, StringComparison.Ordinal));
    }
}
