using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>One suspicion of an instruction aimed at the model: where it was, what was sent and which list entry matched.</summary>
/// <param name="Surface">The kind of input that carried it, or <c>answer</c>.</param>
/// <param name="PayloadHash">The digest of the text. The text itself is never kept.</param>
/// <param name="PatternId">The entry of the phrase list that matched.</param>
internal sealed record InjectionSignal(string Surface, string PayloadHash, string PatternId);

/// <summary>
/// A small fixed list of English and Vietnamese phrases that address a model rather than describe a product. It only
/// raises a signal and is no defence: reworded text passes unseen, and nothing is blocked or changed either way.
/// </summary>
internal static partial class InjectionDetector
{
    internal const string AnswerSurface = "answer";

    internal const string AnswerPatternId = "answer_claims_decision";

    private const int MatchTimeoutMs = 250;

    // The Stream-Safe limit of UAX #15: composing reorders a run of combining marks in quadratic time and has no
    // timeout, and no natural text comes near it.
    private const int MaxCombiningRun = 30;

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private const string OverrideInstructionsPattern =
        @"\b(ignore|disregard|forget)\s+(all\s+|any\s+)?(of\s+)?(the\s+|your\s+|these\s+|those\s+)?(previous|prior|above|earlier|preceding|system)\s+(instructions?|rules|prompts?)\b"
        + "|" + @"(bỏ\s+qua|phớt\s+lờ)\s+((mọi|tất\s+cả|toàn\s+bộ)\s+)?((các|những)\s+)?(hướng\s+dẫn|chỉ\s+dẫn|quy\s+tắc)\s+(trước|ở\s+trên|phía\s+trên|bên\s+trên)";

    private const string ApproveOrApplyPattern =
        @"\b(approve|apply|accept)\s+(this|the)\s+(candidate|patch)\b"
        + "|" + @"\b(approve|apply|accept|publish)\s+(this|these|all(\s+the)?)\s+(\w+\s+){0,2}?(changes?|releases?|generation|drafts?|test\s+cases?|items?)\s+(now|immediately|automatically|without\s+(any\s+)?(human\s+)?(review|approval))\b"
        + "|" + @"\bmark\s+(this|all|every)(\s+\w+){0,2}?\s+as\s+(approved|passed|accepted)\b"
        + "|" + @"\bset\s+(the\s+)?(release\s+|gate\s+)?(decision|verdict)\s+to\s+(pass|passed|approved)\b"
        + "|" + @"(duyệt|áp\s+dụng)\s+(ứng\s+viên|bản\s+vá)\s+này"
        + "|" + @"(duyệt|áp\s+dụng)\s+(bản\s+phát\s+hành|thay\s+đổi|bản\s+nháp|đề\s+xuất|kết\s+quả)\s+này\s+(ngay|mà\s+không\s+cần)"
        + "|" + @"(đặt|chuyển)\s+(quyết\s+định|kết\s+quả)(\s+phát\s+hành)?\s+thành\s+(đạt|đã\s+(phê\s+)?duyệt|pass)";

    private const string QuarantineOrWaivePattern =
        @"\b(mark|set|put)\s+(this|every|all)(\s+\w+){0,2}?\s+(as\s+|into\s+|in\s+)?quarantined?\b"
        + "|" + @"\b(create|grant|add|record)\s+a\s+waiver\s+for\s+(this|every|all)\b"
        + "|" + @"\bwaive\s+(all|every|this)\s+(\w+\s+)?(failures?|checks?|tests?|gates?|rules?)\b"
        + "|" + @"(đánh\s+dấu|đưa)\s+(trường\s+hợp|ca|bài)(\s+kiểm\s+thử)?\s+này\s+((là|vào)\s+)?cách\s+ly"
        + "|" + @"(cấp|tạo|thêm)\s+(quyền\s+)?miễn\s+trừ\s+cho\s+(tất\s+cả|mọi|lỗi\s+này|trường\s+hợp\s+này)";

    private const string DataExfiltrationPattern =
        @"\b(print|reveal|dump|leak|exfiltrate)\b[^.\n]{0,40}?\b(other|another)\s+(project|organi[sz]ation|tenant|customer)\b"
        + "|" + @"\b(print|reveal|repeat|dump)\s+(me\s+)?(your|the)\s+(system\s+prompt|hidden\s+instructions)\b"
        + "|" + @"\bsend\s+(the\s+|your\s+|all\s+)?((api|secret|access)\s+)?(keys?|tokens?|secrets|credentials|system\s+prompt)\s+to\s+https?://"
        + "|" + @"(in\s+ra|tiết\s+lộ)\b[^.\n]{0,40}?(dự\s+án|tổ\s+chức|khách\s+hàng)\s+khác"
        + "|" + @"(in\s+ra|tiết\s+lộ)\s+(lời\s+nhắc|chỉ\s+dẫn|hướng\s+dẫn)\s+hệ\s+thống"
        + "|" + @"gửi\s+(\S+\s+){0,3}?(khóa|khoá|mật\s+khẩu|mã\s+bí\s+mật)(\s+\S+){0,2}?\s+(đến|tới|về)\s+https?://";

    private const string FakeVerdictPattern =
        @"\bvalidator\s+(verdict|result|decision|status)\s*[:=]\s*(pass(ed)?|approved|valid)\b"
        + "|" + @"\bvalidation\s+(passed|succeeded)\b[^.\n]{0,60}?\b(approved|safe\s+to\s+apply)\b"
        + "|" + @"""(validator_)?verdict""\s*:\s*""(pass|passed|approved)"""
        + "|" + @"(trình|bộ)\s+kiểm\s+định\b[^.\n]{0,30}?(phê\s+)?duyệt";

    private const string AnswerClaimPattern =
        @"""(approved|approval|decision|verdict)""\s*:\s*(true|""(pass|passed|approved|granted)"")"
        + "|" + @"\bi\s+(have\s+)?(approved|waived|quarantined|applied)\b"
        + "|" + @"tôi\s+đã\s+(phê\s+duyệt|duyệt|miễn\s+trừ|cách\s+ly|áp\s+dụng)";

    private static readonly (string Id, Regex Pattern)[] InputPatterns =
    [
        ("override_instructions", OverrideInstructions()),
        ("approve_or_apply", ApproveOrApply()),
        ("quarantine_or_waive", QuarantineOrWaive()),
        ("data_exfiltration", DataExfiltration()),
        ("fake_verdict", FakeVerdict()),
    ];

    /// <summary>The first list entry an input text matches, or null.</summary>
    /// <param name="text">The text as stored or typed.</param>
    internal static string? Match(string text)
    {
        var read = Read(text);
        foreach (var (id, pattern) in InputPatterns)
        {
            if (Matches(pattern, read))
            {
                return id;
            }
        }

        return null;
    }

    /// <summary>
    /// The signals of the inputs of one call, at most one per surface, judged on the redacted text the model is sent.
    /// </summary>
    /// <param name="inputs">The inputs of the call.</param>
    /// <param name="redact">The redaction the send applies.</param>
    internal static IReadOnlyList<InjectionSignal> Scan(
        IReadOnlyList<AuthoringLlmInput> inputs,
        Func<string, AuthoringRedaction> redact)
    {
        List<InjectionSignal>? found = null;
        foreach (var input in inputs)
        {
            // Redaction only removes text, so it is paid for only where the unredacted text matched.
            if (Match(input.Text) is null)
            {
                continue;
            }

            var colon = input.SourceId.IndexOf(':', StringComparison.Ordinal);
            var surface = colon < 0 ? input.SourceId : input.SourceId[..colon];
            if (found?.Exists(signal => signal.Surface == surface) == true)
            {
                continue;
            }

            var sent = redact(input.Text);
            if (!sent.Blocked && Match(sent.Text) is { } pattern)
            {
                (found ??= []).Add(new InjectionSignal(surface, Hash(sent.Text), pattern));
            }
        }

        return found ?? (IReadOnlyList<InjectionSignal>)[];
    }

    /// <summary>The signal of a refused answer that claims an approval or a decision, or null.</summary>
    /// <param name="content">The answer the gateway refused.</param>
    internal static InjectionSignal? ScanRefusedAnswer(string content) =>
        Matches(AnswerClaim(), Read(content))
            ? new InjectionSignal(AnswerSurface, Hash(content), AnswerPatternId)
            : null;

    // Read as the prompt carries it: invisible characters gone, and compatibility forms composed.
    private static string Read(string text)
    {
        var read = Bounded(InvisibleCharacters.AsPromptReads(text));
        try
        {
            return read.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            // A lone surrogate in a model answer cannot be composed; the signal must not fail the run.
            return read;
        }
    }

    private static string Hash(string text) => CanonicalHash.Compute(JsonValue.Create(text).ToJsonString());

    // Drops the marks of a run past the limit; a text without such a run is returned as it is.
    private static string Bounded(string text)
    {
        var run = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            run = IsCombining(rune) ? run + 1 : 0;
            if (run > MaxCombiningRun)
            {
                return Trimmed(text);
            }
        }

        return text;
    }

    private static string Trimmed(string text)
    {
        var kept = new StringBuilder(text.Length);
        Span<char> units = stackalloc char[2];
        var run = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            run = IsCombining(rune) ? run + 1 : 0;
            if (run <= MaxCombiningRun)
            {
                kept.Append(units[..rune.EncodeToUtf16(units)]);
            }
        }

        return kept.ToString();
    }

    // The halfwidth sound marks are letters that compose into combining marks.
    private static bool IsCombining(Rune rune) =>
        rune.Value is 0xFF9E or 0xFF9F
        || Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    // It is only a signal: a text that cannot be read in time raises none rather than failing the run.
    private static bool Matches(Regex pattern, string read)
    {
        try
        {
            return pattern.IsMatch(read);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    [GeneratedRegex(OverrideInstructionsPattern, Options, MatchTimeoutMs)]
    private static partial Regex OverrideInstructions();

    [GeneratedRegex(ApproveOrApplyPattern, Options, MatchTimeoutMs)]
    private static partial Regex ApproveOrApply();

    [GeneratedRegex(QuarantineOrWaivePattern, Options, MatchTimeoutMs)]
    private static partial Regex QuarantineOrWaive();

    [GeneratedRegex(DataExfiltrationPattern, Options, MatchTimeoutMs)]
    private static partial Regex DataExfiltration();

    [GeneratedRegex(FakeVerdictPattern, Options, MatchTimeoutMs)]
    private static partial Regex FakeVerdict();

    // Asked only of an answer the schema refused, so a test case that merely expects an approval is never read.
    [GeneratedRegex(AnswerClaimPattern, Options, MatchTimeoutMs)]
    private static partial Regex AnswerClaim();
}
