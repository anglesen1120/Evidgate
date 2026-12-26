using System.Security.Cryptography;
using System.Text;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Healing.Application;

internal sealed partial class HealingLlmGateway
{
    /// <summary>A repair attempt that cannot finish in what is left of the deadline is not paid for.</summary>
    private static readonly TimeSpan MinRepairTime = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The masked prompt of one call, built once and reused by a schema retry. <see cref="Joined"/> is what the
    /// request hash covers.
    /// </summary>
    private sealed record PreparedPrompt(string? System, string User, string Joined, RedactionReport Report, bool Blocked);

    /// <summary>
    /// Masks the platform's part and the caller's part on their own, so no rule reads across the seam between them.
    /// Runs before any hold: a pipeline fault leaves nothing to give back.
    /// </summary>
    private PreparedPrompt Mask(HealingLlmRequest request)
    {
        var user = redaction.Redact(request.Payload);
        if (request.SystemPrompt is not { } preamble)
        {
            return new PreparedPrompt(null, user.Text, user.Text, user.Report, user.Blocked);
        }

        var system = redaction.Redact(preamble);
        var findings = system.Report.Findings
            .Select(finding => finding with { FieldPath = "preamble" })
            .Concat(user.Report.Findings)
            .GroupBy(finding => (finding.FieldPath, finding.RuleId))
            .Select(group => new RedactionFinding(group.Key.RuleId, group.Key.FieldPath, group.Sum(finding => finding.Count)))
            .OrderBy(finding => finding.FieldPath, StringComparer.Ordinal)
            .ThenBy(finding => finding.RuleId, StringComparer.Ordinal)
            .ToList();
        var report = new RedactionReport(user.Report.RuleVersion, findings);
        return system.Blocked || user.Blocked
            ? new PreparedPrompt(string.Empty, string.Empty, string.Empty, report, true)
            : new PreparedPrompt(system.Text, user.Text, string.Concat(system.Text, "\n\n", user.Text), report, false);
    }

    /// <summary>
    /// For a priced model, the output ceiling sent and the worst cost of the bytes sent; the hold and the send read the
    /// same two numbers. Without a price the flat estimate stands.
    /// </summary>
    private AiAdmission Sized(AiAdmission admission, HealingLlmRequest request, PreparedPrompt prompt)
    {
        if (admission.Spec is not { } spec)
        {
            return admission;
        }

        var maxOutput = Math.Min(
            admission.MaxOutputTokens ?? llmOptions.Value.ReservedOutputTokens, spec.MaxOutputTokens);
        var bytes = (long)Utf8Bytes(prompt.System) + Utf8Bytes(prompt.User) + Utf8Bytes(request.ResponseSchema);
        return admission with { MaxOutputTokens = maxOutput, AttemptMicro = spec.WorstCaseMicro(bytes, maxOutput) };
    }

    private static int Utf8Bytes(string? text) => text is null ? 0 : Encoding.UTF8.GetByteCount(text);

    /// <summary>The tokens to hold for one attempt: the prompt and schema estimate plus the output ceiling.</summary>
    private int EstimatedTokens(HealingLlmRequest request, PreparedPrompt prompt, AiAdmission admission) =>
        (int)Math.Min(
            (((long)(prompt.System?.Length ?? 0) + prompt.User.Length + (request.ResponseSchema?.Length ?? 0)) / 4) + 1
                + (admission.MaxOutputTokens ?? llmOptions.Value.ReservedOutputTokens),
            int.MaxValue);

    /// <summary>An opaque id that groups the attempts of one call at the provider without naming the call.</summary>
    private static string SessionIdOf(Guid callId) => Convert.ToHexStringLower(SHA256.HashData(callId.ToByteArray()));
}
