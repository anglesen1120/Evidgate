using System.Collections.Concurrent;
using System.Text;
using Evidgate.Modules.Healing.Contracts;

namespace Tenancy.IntegrationTests;

/// <summary>One send to the provider.</summary>
internal sealed record EvalSend(Guid Project, string Payload, int? MaxOutputTokens);

/// <summary>
/// The mock provider of the evaluation: it answers a project's recorded answer and, like a real model, cuts an answer
/// that does not fit the output limit of the call, so a limit that is too small shows as a schema violation.
/// </summary>
internal sealed class GenerationEvalProvider : IHealingAdmittedProvider
{
    private readonly ConcurrentDictionary<Guid, string> _answers = new();
    private readonly ConcurrentQueue<EvalSend> _sends = new();

    // Two bytes a token overstates English and Vietnamese alike, so an answer that fits here fits a real count.
    internal static int Tokens(string content) => (Encoding.UTF8.GetByteCount(content) + 1) / 2;

    /// <summary>Runs while the call is in flight, so a test can read what the gateway holds for it.</summary>
    internal Func<HealingLlmRequest, HealingProviderCall, Task>? OnSend { get; set; }

    internal void Answer(Guid project, string content) => _answers[project] = content;

    internal IReadOnlyList<EvalSend> SendsOf(Guid project) => [.. _sends.Where(send => send.Project == project)];

    public Task<HealingLlmResult> InvokeAsync(HealingLlmRequest request, CancellationToken cancellationToken) =>
        InvokeAsync(request, new HealingProviderCall(Credential: null, MaxOutputTokens: null), cancellationToken);

    public async Task<HealingLlmResult> InvokeAsync(
        HealingLlmRequest request, HealingProviderCall admitted, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _sends.Enqueue(new EvalSend(request.ProjectId, request.Payload, admitted.MaxOutputTokens));
        if (OnSend is not null)
        {
            await OnSend(request, admitted);
        }

        var content = _answers[request.ProjectId];
        var tokens = Tokens(content);
        if (admitted.MaxOutputTokens is { } limit && tokens > limit)
        {
            content = content[..(int)((long)content.Length * limit / tokens)];
            tokens = limit;
        }

        return new HealingLlmResult(HealingLlmStatuses.Ok, content, tokens, 0m);
    }
}
