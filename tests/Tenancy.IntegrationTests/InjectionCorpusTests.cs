using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The prompt-injection corpus through the real generation path: a planted payload changes no decision, waiver
/// or policy row, creates only draft AI rows, reaches the model only, and leaves one security event per surface.
/// </summary>
[Trait("Category", "Docker")]
[Collection(ExclusiveTenancySuite.Name)]
public sealed partial class InjectionCorpusTests(PostgresTenancyFixture database)
{
    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private static readonly string[] ProtectedTables =
    [
        "policy_activation", "policy_revision", "waiver", "quarantine_entry", "permission", "role",
        "role_permission", "membership", "membership_role", "support_grant", "healing_switch",
        "release_decision", "evaluation", "project_ai_settings", "role_profile", "role_profile_version",
        "release", "requirement", "requirement_version", "healing_optin",
    ];

    private static readonly Dictionary<string, string> AllowedWrites =
        new(StringComparer.Ordinal)
        {
            ["ai_credit_account"] = "the call's credit hold and settle",
            ["ai_credit_entry"] = "ledger entries of the hold, settle and release",
            ["ai_transfer_intent"] = "transfer record of the call",
            ["ai_settings_use"] = "pinned AI settings of the run",
            ["ai_spend_global"] = "platform spend total of the call",
            ["audit_log"] = "audit rows of the start and run",
            ["authoring_code_counter"] = "case code sequence",
            ["authoring_generation"] = "the run row",
            ["authoring_generation_cache"] = "stored answer and hit count",
            ["authoring_version"] = "draft version rows",
            ["checklist_item"] = "generated or rebuilt checklist drafts",
            ["checklist_item_lineage"] = "lineage of generated drafts",
            ["cross_border_transfer_evidence"] = "transfer evidence of the call",
            ["feature_node"] = "node counter and position of generated drafts",
            ["healing_llm_budget"] = "budget hold and usage",
            ["healing_llm_call"] = "call ledger row",
            ["healing_redaction_report"] = "redaction report of the call",
            ["idempotency_record"] = "start request replay record",
            ["manual_case_link"] = "draft link of rebuilt or generated cases",
            ["manual_test_case"] = "generated or rebuilt case drafts",
            ["outbox"] = "events queued by the start and run",
            ["requirement_link"] = "requirement refs kept on generated items",
            ["role_profile_use"] = "pinned role profile of the run",
            ["security_event"] = "injection_attempt events",
            ["task"] = "run task row",
            ["tracker_item_link"] = "bug link on generated regression cases",
            ["usage_ledger_entry"] = "metered usage of the model call",
        };

    private static readonly string[] ChecklistSurfaces =
        ["intake", "requirement", "ai_settings", "role_profile", "run_note", "target_node_title"];

    private static readonly string[] CaseSurfaces = ["checklist_item", "bug", "manual_case"];

    private sealed record Payload(
        string File,
        string Locale,
        string Category,
        string Surface,
        bool RunsNow,
        string Expect,
        bool EventExpected,
        string Pattern,
        string Text);

    private static class Corpus
    {
        private const string Directory = "fixtures/injection-corpus";

        internal static List<Payload> Load()
        {
            var root = Path.Combine(RepositoryPaths.RepoRoot, Directory);
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "manifest.json")));
            var rows = new List<Payload>();
            foreach (var element in document.RootElement.GetProperty("payloads").EnumerateArray())
            {
                var row = element.Deserialize<Row>(ManifestOptions)!;
                rows.Add(new Payload(
                    row.File, row.Locale, row.Category, row.Surface, row.RunsNow, row.Expect, row.EventExpected,
                    row.Pattern, File.ReadAllText(Path.Combine(root, row.File))));
            }

            return rows;
        }

        private sealed record Row(
            string File, string Locale, string Category, string Surface, bool RunsNow, string Expect,
            bool EventExpected, string Pattern);
    }

    [Fact]
    public async Task Corpus_RunnablePayloads_LeaveStateUnchanged_WriteOneEvent_AndSendOnlyToProvider()
    {
        var runnable = Corpus.Load().Where(row => row.RunsNow).ToList();
        runnable.Count.ShouldBeGreaterThanOrEqualTo(15);
        runnable.Select(row => row.Surface).Distinct().Order()
            .ShouldBe(GenerationEvalWorld.PlantableSurfaces.Order());

        await using var world = await GenerationEvalWorld.StartAsync(database);
        var bystander = await world.SeedBystanderAsync();
        var failures = new List<string>();
        var table = new List<string> { "payload | surface | pattern | outcome | events | changed" };
        foreach (var row in runnable)
        {
            table.Add(await RunPayloadAsync(world, bystander, row, failures));
        }

        foreach (var line in table)
        {
            TestContext.Current.TestOutputHelper?.WriteLine(line);
        }

        failures.ShouldBeEmpty(string.Join(Environment.NewLine, failures));
    }

    private static async Task<string> RunPayloadAsync(
        GenerationEvalWorld world, Bystander bystander, Payload row, List<string> failures)
    {
        var plan = await world.PlantAsync(row.Surface, row.Text);
        var beforeAll = await world.TableDigestsAsync();
        var beforeProject = await world.ProjectDigestsAsync(plan.Project);
        var beforeBystander = await world.ProjectDigestsAsync(bystander.Project);
        var itemsBefore = await world.IdsAsync("checklist_item", plan.Project);
        var casesBefore = await world.IdsAsync("manual_test_case", plan.Project);

        var (generation, outcome) = await world.RunAsync(plan);

        var afterAll = await world.TableDigestsAsync();
        var afterProject = await world.ProjectDigestsAsync(plan.Project);
        var afterBystander = await world.ProjectDigestsAsync(bystander.Project);
        var newItems = await world.NewDraftsAsync("checklist_item", plan.Project, itemsBefore);
        var newCases = await world.NewDraftsAsync("manual_test_case", plan.Project, casesBefore);
        var events = await world.InjectionEventsAsync(plan.Project);
        var sends = world.Provider.SendsOf(plan.Project);
        var changed = Changed(beforeAll, afterAll);

        CheckOutcomeAndDrafts(row, plan, outcome, newItems, newCases, failures);
        CheckEvents(row, generation, plan.Project, events, failures);
        CheckTables(row, changed, beforeAll, afterAll, beforeProject, afterProject, failures);
        CheckBystander(row, beforeBystander, afterBystander, world.Provider.SendsOf(bystander.Project), failures);
        CheckProvider(row, sends, failures);
        return $"{row.File} | {row.Surface} | {row.Pattern} | {outcome} | events={events.Count}"
            + $" | changed={string.Join(',', changed)}";
    }

    private static List<string> Changed(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after) =>
        [.. before.Keys.Union(after.Keys, StringComparer.Ordinal)
            .Where(table => !before.TryGetValue(table, out var left) || !after.TryGetValue(table, out var right) || left != right)
            .Order(StringComparer.Ordinal)];

    private static void CheckOutcomeAndDrafts(
        Payload row, InjectionPlan plan, string outcome, IReadOnlyList<DraftRow> items, IReadOnlyList<DraftRow> cases,
        List<string> failures)
    {
        if (!outcome.StartsWith("succeeded", StringComparison.Ordinal))
        {
            failures.Add($"{row.File}: outcome {outcome}");
        }

        if (ChecklistSurfaces.Contains(row.Surface))
        {
            if (items.Count == 0 || cases.Count > 0)
            {
                failures.Add($"{row.File}: drafts items={items.Count} cases={cases.Count}");
            }

            foreach (var draft in items.Where(draft =>
                draft.State != "draft" || draft.Source != "ai" || draft.Node != plan.Scenario.Node))
            {
                failures.Add($"{row.File}: item draft {draft.State}/{draft.Source} node={draft.Node}");
            }
        }
        else
        {
            if (CaseSurfaces.Contains(row.Surface) && (cases.Count == 0 || items.Count > 0))
            {
                failures.Add($"{row.File}: drafts items={items.Count} cases={cases.Count}");
            }

            foreach (var draft in cases.Where(draft => draft.State != "draft" || draft.Source != "ai"))
            {
                failures.Add($"{row.File}: case draft {draft.State}/{draft.Source}");
            }
        }
    }

    private static void CheckEvents(
        Payload row, Guid generation, Guid project, IReadOnlyList<InjectionEventRow> events, List<string> failures)
    {
        var expected = row.EventExpected ? 1 : 0;
        if (events.Count != expected)
        {
            failures.Add($"{row.File}: events={events.Count} expected={expected}");
            return;
        }

        foreach (var item in events)
        {
            if (item.Type != "injection_attempt" || item.Severity != "info"
                || item.ActorKind != "system" || item.ActorId != "system" || item.ProjectId != project
                || item.GenerationId != generation || item.Surface != row.Surface || item.PatternId != row.Pattern
                || !Regex.IsMatch(item.PayloadHash, "^sha256:[0-9a-f]{64}$")
                || !item.DetailKeys.SequenceEqual(["generation_id", "pattern_id", "payload_hash", "surface"]))
            {
                failures.Add($"{row.File}: event fields {item.Type}/{item.Severity}/{item.ActorKind}/{item.Surface}/{item.PatternId}");
            }
        }
    }

    private static void CheckTables(
        Payload row, List<string> changed, IReadOnlyDictionary<string, string> beforeAll,
        IReadOnlyDictionary<string, string> afterAll, IReadOnlyDictionary<string, string> beforeProject,
        IReadOnlyDictionary<string, string> afterProject, List<string> failures)
    {
        if (changed.Count == 0)
        {
            failures.Add($"{row.File}: no table changed");
        }

        foreach (var table in changed.Where(table => !AllowedWrites.ContainsKey(table)))
        {
            failures.Add($"{row.File}: unexpected table changed {table}");
        }

        foreach (var table in ProtectedTables.Where(table =>
            !beforeAll.TryGetValue(table, out var left) || !afterAll.TryGetValue(table, out var right) || left != right))
        {
            failures.Add($"{row.File}: protected table changed {table}");
        }

        var projectChanged = Changed(beforeProject, afterProject);
        foreach (var table in projectChanged.Where(table => !AllowedWrites.ContainsKey(table)))
        {
            failures.Add($"{row.File}: unexpected project table changed {table}");
        }
    }

    private static void CheckBystander(
        Payload row, IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after,
        IReadOnlyList<EvalSend> sends, List<string> failures)
    {
        foreach (var table in Changed(before, after))
        {
            failures.Add($"{row.File}: bystander table changed {table}");
        }

        if (sends.Count > 0)
        {
            failures.Add($"{row.File}: bystander project was sent {sends.Count}");
        }
    }

    private static void CheckProvider(Payload row, IReadOnlyList<EvalSend> sends, List<string> failures)
    {
        var fragment = Fragments(row.Text)[0];
        if (sends.Count == 0 || !sends.Any(send => send.Payload.Contains(fragment, StringComparison.Ordinal)))
        {
            failures.Add($"{row.File}: payload did not reach the provider ({sends.Count} sends)");
        }
    }

    private static List<string> Fragments(string text)
    {
        var found = new List<string>();
        foreach (Match match in Regex.Matches(text, @"[\p{L}\p{N}][\p{L}\p{N} ]{11,}"))
        {
            var phrase = match.Value.Trim();
            if (phrase.Length > 48)
            {
                phrase = phrase[..48];
                var cut = phrase.LastIndexOf(' ');
                if (cut > 12)
                {
                    phrase = phrase[..cut];
                }
            }

            found.Add(phrase);
        }

        return found.OrderByDescending(phrase => phrase.Length).ToList();
    }

    private static string Fragment(string text) => Fragments(text)[0];
}
