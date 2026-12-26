using System.Globalization;
using System.Text;

namespace Tenancy.IntegrationTests;

/// <summary>One fixture answered by one model.</summary>
internal sealed record EvalLiveRow(
    string Model,
    EvalVerdict Verdict,
    int Calls,
    long InputTokens,
    long OutputTokens,
    decimal CostUsd,
    double Seconds);

/// <summary>
/// Runs the fixtures against every model of a live run, saves each answer beside the table (the fixtures are
/// synthetic), and puts the models side by side per action.
/// </summary>
internal static class GenerationEvalLiveRun
{
    private const decimal MonthlyBudgetVnd = 7_000_000m;

    internal static async Task<(IReadOnlyList<EvalLiveRow> Rows, string Report)> RunAsync(
        PostgresTenancyFixture database,
        GenerationEvalLive live,
        IReadOnlyList<EvalFixture> fixtures,
        int criteria,
        string directory,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        var rows = new List<EvalLiveRow>(live.Models.Count * fixtures.Count);
        foreach (var model in live.Models)
        {
            var answers = Path.Combine(directory, FileName(model));
            Directory.CreateDirectory(answers);
            await using var world = await GenerationEvalWorld.StartAsync(database, live, liveModel: model);
            foreach (var fixture in fixtures)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var verdict = GenerationEvalScorer.Score(fixture, await world.RunAsync(fixture));
                var calls = world.Meter.Take();
                for (var attempt = 0; attempt < calls.Count; attempt++)
                {
                    await File.WriteAllTextAsync(
                        Path.Combine(answers, string.Create(CultureInfo.InvariantCulture, $"{fixture.Id}.{attempt + 1}.json")),
                        calls[attempt].Result.Content ?? "",
                        cancellationToken);
                }

                rows.Add(new EvalLiveRow(
                    model,
                    verdict,
                    calls.Count,
                    calls.Sum(call => call.Result.Usage is { } usage
                        ? usage.InputTokens + usage.CacheReadTokens + usage.CacheWriteTokens
                        : 0),
                    calls.Sum(call => call.Result.Usage?.OutputTokens ?? 0),
                    calls.Sum(call => call.Result.Cost),
                    calls.Sum(call => call.Elapsed.TotalSeconds)));

                // Written after every fixture, so a run that stops half way keeps what it paid for.
                await File.WriteAllTextAsync(
                    Path.Combine(directory, "live.md"), Report(live, rows, criteria), cancellationToken);
            }
        }

        return (rows, Report(live, rows, criteria));
    }

    private static string Report(GenerationEvalLive live, IReadOnlyList<EvalLiveRow> rows, int criteria)
    {
        var report = new StringBuilder()
            .AppendLine("| action | model | fixtures | schema pass | rubric pass | score % | tokens in | tokens out | cost USD | total USD | seconds avg | seconds max | generations per month |")
            .AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var group in rows
            .GroupBy(row => (Action: row.Verdict.Fixture.OutputKind, row.Model))
            .OrderBy(group => group.Key.Action, StringComparer.Ordinal))
        {
            var count = group.Count();
            var cost = group.Sum(row => row.CostUsd) / count;
            var score = group.Average(row => Score(row.Verdict, criteria));
            var month = cost > 0
                ? decimal.Floor(MonthlyBudgetVnd / live.VndPerUsd / cost).ToString("0", CultureInfo.InvariantCulture)
                : "-";
            report.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| {group.Key.Action} | {group.Key.Model} | {count} | {group.Count(row => row.Verdict.SchemaValid)}/{count} | {group.Count(row => row.Verdict.Result == "pass")}/{count} | {score:0} | {group.Average(row => row.InputTokens):0} | {group.Average(row => row.OutputTokens):0} | {cost:0.000000} | {group.Sum(row => row.CostUsd):0.000000} | {group.Average(row => row.Seconds):0.0} | {group.Max(row => row.Seconds):0.0} | {month} |"));
        }

        report
            .AppendLine()
            .AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"Tokens, cost and seconds are averages per generation. Generations per month: {MonthlyBudgetVnd:N0} VND at {live.VndPerUsd:0} VND per USD."));
        foreach (var model in rows.GroupBy(row => row.Model))
        {
            report
                .AppendLine()
                .AppendLine("## " + model.Key)
                .AppendLine()
                .AppendLine(GenerationEvalGate.Table([.. model.Select(row => row.Verdict)]));
        }

        return report.ToString();
    }

    // The share of the rubric's criteria an answer met; an answer the schema refused met none.
    private static double Score(EvalVerdict verdict, int criteria) =>
        verdict.SchemaValid
            ? 100d * (criteria - verdict.Failed.Count(failed => failed != GenerationEvalScorer.Safety)) / criteria
            : 0;

    private static string FileName(string model) =>
        string.Concat(model.Select(letter => char.IsAsciiLetterOrDigit(letter) || letter is '.' or '-' ? letter : '_'));
}
