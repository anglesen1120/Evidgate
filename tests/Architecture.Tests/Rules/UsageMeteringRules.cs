using System.Text;

namespace Architecture.Tests.Rules;

/// <summary>
/// 00 §9.1: usage metering is an internal module call, never a public endpoint. Only the Usage module that owns the
/// ledger and the Ingestion module that meters an accepted batch may name <c>IUsageLedger</c>, and the metering handler
/// itself is DB-to-DB, so no HTTP client may appear in it. The usage task type has one owner,
/// <c>UsageBatchAcceptedContract</c>, which the raw report's evidence transaction reads; the ingest route keeps its own
/// literal (<c>IngestEventBatchHandler.UsageTaskType</c>, which the metering handler also takes its task type from) and
/// a parity test pins the two spellings equal, so the rule below allow-lists the files of both. It has exactly two
/// producers — the ingest commit and the raw report's evidence transaction — plus the handler that consumes it; a
/// reprocess path adding itself to that set is a double bill. Moving the ingest literal onto the contract is the
/// events-route owner's follow-up. The handler and the repair of a lost message share one entry builder, which takes its
/// billing key from the contract and so belongs to the set.
/// </summary>
public static class UsageMeteringRules
{
    /// <summary>Every hand-written C# file the rules scan lives here.</summary>
    public const string SourceRoot = "src/";

    /// <summary>The one task handler that meters an accepted batch into the ledger.</summary>
    public const string MeteringHandlerPath =
        "src/Modules/Evidgate.Modules.Ingestion/Application/MeterEventBatchTaskHandler.cs";

    /// <summary>The one builder of an accepted batch's ledger entry, which the handler and the repair sweep call.</summary>
    public const string MeteringPath =
        "src/Modules/Evidgate.Modules.Ingestion/Application/AcceptedBatchMetering.cs";

    /// <summary>The shared contract that owns the usage row's task type, payload, aggregate and key.</summary>
    public const string UsageContractPath =
        "src/Modules/Evidgate.Modules.Ingestion.Contracts/UsageBatchAcceptedContract.cs";

    /// <summary>The second producer of the row: the evidence transaction that meters a parsed report's events.</summary>
    public const string ReportMeteringPath =
        "src/Modules/Evidgate.Modules.Evidence/Application/ParseRawReportTask.Metering.cs";

    private const string UsageTaskType = "usage.batch_accepted";

    private const string TaskTypeConstant = "UsageTaskType";

    private const string SharedContract = "UsageBatchAcceptedContract";

    /// <summary>The assembly (by its source directory) whose code owns the ledger.</summary>
    private static readonly string[] LedgerOwners =
    [
        "src/Modules/Evidgate.Modules.Usage/",
        "src/Modules/Evidgate.Modules.Usage.Contracts/",
    ];

    /// <summary>
    /// The modules outside Usage allowed to call the ledger: the ingest-side emitter, the AI credit writer, and the
    /// storage roll-up's one file. The Evidence module is otherwise not a ledger caller, so its roll-up is named exactly.
    /// </summary>
    private static readonly string[] LedgerCallers =
    [
        "src/Modules/Evidgate.Modules.Ingestion/",
        "src/Modules/Evidgate.Modules.Healing/",
        "src/Modules/Evidgate.Modules.Evidence/Application/StorageUsage/StorageUsageRollup.cs",
    ];

    /// <summary>
    /// Every file allowed to name the usage task type: the contract that owns it, its two producers (the ingest commit
    /// and the raw report's evidence transaction), the one handler that consumes it and the entry builder behind it.
    /// </summary>
    private static readonly string[] Emitters =
    [
        "src/Modules/Evidgate.Modules.Ingestion/Application/Commands/IngestEventBatch.cs",
        "src/Modules/Evidgate.Modules.Ingestion/Application/Commands/IngestEventBatch.Commit.cs",
        MeteringHandlerPath,
        MeteringPath,
        UsageContractPath,
        ReportMeteringPath,
    ];

    /// <summary>The HTTP references the metering step may never carry (00 §5.7 P5).</summary>
    private static readonly string[] HttpClientTokens = ["HttpClient", "System.Net.Http"];

    /// <summary>Minimal-API route registrations: a file carrying one exposes an HTTP surface.</summary>
    private static readonly string[] RouteMappings =
        ["MapGet(", "MapPost(", "MapPut(", "MapPatch(", "MapDelete(", "MapGroup("];

    /// <summary>The gate question a hot path builds before it commits metered work.</summary>
    private const string GateQuestion = "new QuotaCheckRequest(";

    /// <summary>The member that decides whether the organization-wide counter is charged as well.</summary>
    private const string ScopeMember = "IncludeTenantScope";

    /// <summary>
    /// Gate questions that leave the scope to the record's default, one violation each. The default asks about one
    /// scope; a hot path that meters a project's work has to decide whether the organization's cap applies to it too,
    /// and a silent default is how that decision is forgotten — the gate then admits work no org-wide limit counts.
    /// </summary>
    /// <param name="files">The scanned sources, repo-relative.</param>
    /// <returns>One violation per question that does not name its scope.</returns>
    public static IReadOnlyList<string> FindImplicitScopeViolations(IEnumerable<(string Path, string Text)> files) =>
        [.. files
            .Where(file => InSourceRoot(file.Path))
            .SelectMany(file => Questions(file.Text)
                .Where(arguments => !arguments.Contains(ScopeMember, StringComparison.Ordinal))
                .Select(_ => $"{file.Path} builds a QuotaCheckRequest without {ScopeMember}: the scope it charges must be named"))];

    /// <summary>The argument list of every gate question in the file, with its comments removed.</summary>
    private static IEnumerable<string> Questions(string text)
    {
        var code = Code(text);

        for (var at = code.IndexOf(GateQuestion, StringComparison.Ordinal);
             at >= 0;
             at = code.IndexOf(GateQuestion, at + GateQuestion.Length, StringComparison.Ordinal))
        {
            var depth = 0;

            for (var index = at + GateQuestion.Length - 1; index < code.Length; index++)
            {
                depth += code[index] switch { '(' => 1, ')' => -1, _ => 0 };

                if (depth == 0)
                {
                    yield return code[(at + GateQuestion.Length)..index];
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Files that name the ledger from an HTTP surface, one violation each. This holds inside the allowed modules too:
    /// metering is an internal module call (00 §9.1), so a route that billed directly would be a second, unguarded path.
    /// </summary>
    public static IReadOnlyList<string> FindEndpointMeteringViolations(IEnumerable<(string Path, string Text)> files) =>
        [.. files
            .Where(file => InSourceRoot(file.Path))
            .Where(file => Code(file.Text).Contains("IUsageLedger", StringComparison.Ordinal))
            .Where(file => IsEndpoint(file.Path, Code(file.Text)))
            .Select(file =>
                $"{file.Path} names IUsageLedger from an HTTP surface: metering is an internal module call, never a route")];

    /// <summary>True for a file in an <c>Endpoints</c> directory or one that registers a route itself.</summary>
    public static bool IsEndpoint(string path, string text) =>
        path.Contains("/Endpoints/", StringComparison.Ordinal)
        || RouteMappings.Any(mapping => text.Contains(mapping, StringComparison.Ordinal));

    /// <summary>Files that name the ledger outside the modules that own or call it, one violation each.</summary>
    public static IReadOnlyList<string> FindLedgerReferenceViolations(IEnumerable<(string Path, string Text)> files) =>
        [.. files
            .Where(file => InSourceRoot(file.Path))
            .Where(file => Code(file.Text).Contains("IUsageLedger", StringComparison.Ordinal))
            .Where(file => !LedgerOwners.Concat(LedgerCallers).Any(owner => file.Path.StartsWith(owner, StringComparison.Ordinal)))
            .Select(file => $"{file.Path} references IUsageLedger outside the Usage module and its ingest caller")];

    /// <summary>Every HTTP reference of one file, one violation each (the metering step must stay DB-to-DB).</summary>
    public static IReadOnlyList<string> FindNetworkViolations(string path, string text) =>
        [.. HttpClientTokens
            .Where(token => Code(text).Contains(token, StringComparison.Ordinal))
            .Select(token => $"{path} references {token}: the metering step is a DB-to-DB task, never a network call")];

    /// <summary>
    /// Files that name the usage task type outside the emitter set, plus an emitter that stopped defining it: both mean
    /// the metering producer moved, which is the one thing this rule exists to notice.
    /// </summary>
    public static IReadOnlyList<string> FindEmitterViolations(IEnumerable<(string Path, string Text)> files)
    {
        var naming = files
            .Where(file => InSourceRoot(file.Path))
            .Where(file => MentionsUsageTask(file.Text))
            .Select(file => file.Path)
            .ToList();

        var violations = new List<string>();

        foreach (var path in naming.Except(Emitters, StringComparer.Ordinal))
        {
            violations.Add($"{path} names the usage task type '{UsageTaskType}'; only its contract and its two producers — the ingest commit and the raw report parse — may");
        }

        foreach (var path in Emitters.Except(naming, StringComparer.Ordinal))
        {
            violations.Add($"{path} no longer names the usage task type '{UsageTaskType}'; the emitter set moved");
        }

        return violations;
    }

    private static bool InSourceRoot(string path) => path.StartsWith(SourceRoot, StringComparison.Ordinal);

    private static bool MentionsUsageTask(string text) =>
        Code(text).Contains(UsageTaskType, StringComparison.Ordinal)
        || Code(text).Contains(TaskTypeConstant, StringComparison.Ordinal)
        // A producer that reaches the row through the shared contract must be caught as well: the literal now lives
        // there once, so the type name is what a second writer would carry.
        || Code(text).Contains(SharedContract, StringComparison.Ordinal);

    /// <summary>
    /// The file's code with its <c>//</c> and <c>/* */</c> comments removed: a doc comment naming the ledger or a plan id
    /// is not a reference, and a rule that counted prose would fail on a composition root's own comment.
    /// </summary>
    private static string Code(string text)
    {
        var builder = new StringBuilder(text.Length);
        var inBlock = false;

        foreach (var line in text.Split('\n'))
        {
            var current = line;

            if (inBlock)
            {
                var close = current.IndexOf("*/", StringComparison.Ordinal);
                if (close < 0)
                {
                    continue;
                }

                current = current[(close + 2)..];
                inBlock = false;
            }

            while (current.IndexOf("/*", StringComparison.Ordinal) is var start and >= 0)
            {
                var end = current.IndexOf("*/", start + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    current = current[..start];
                    inBlock = true;
                    break;
                }

                current = current[..start] + current[(end + 2)..];
            }

            var comment = current.IndexOf("//", StringComparison.Ordinal);
            if (comment >= 0)
            {
                current = current[..comment];
            }

            builder.Append(current).Append('\n');
        }

        return builder.ToString();
    }
}
