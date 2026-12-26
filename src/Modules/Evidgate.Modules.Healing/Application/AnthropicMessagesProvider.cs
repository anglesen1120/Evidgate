using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Domain;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// The real provider: the Anthropic Messages API, spoken directly or through a compatible gateway, streamed, over a
/// typed <see cref="HttpClient"/> whose base address, egress pin and key the host configures.
/// </summary>
/// <remarks>
/// A provider answer, a broken exchange and the deadline come back as a result, so every attempt is recorded; only the
/// caller's cancellation and a send that never left (<see cref="HealingLlmNotSentException"/>) throw. It resends once,
/// only after a refusal that says nothing ran (429 with <c>Retry-After</c>, 529) and only while the deadline still has
/// room: any other resend could bill the call twice. It logs nothing and keeps neither prompt nor answer.
/// </remarks>
internal sealed class AnthropicMessagesProvider(
    HttpClient client,
    AiModelCatalog catalog,
    IOptions<HealingLlmOptions> options,
    TimeProvider time,
    IOptions<HealingProviderOptions> providerOptions)
    : IHealingAdmittedProvider
{
    private const string ApiVersion = "2023-06-01";

    // A resend is worth placing only while the deadline leaves this much after the wait.
    private static readonly TimeSpan ResendRoom = TimeSpan.FromSeconds(10);

    private static readonly string UserAgent =
        $"evidgate/{typeof(AnthropicMessagesProvider).Assembly.GetName().Version?.ToString(3)}";

    /// <inheritdoc />
    public Task<HealingLlmResult> InvokeAsync(HealingLlmRequest request, CancellationToken cancellationToken) =>
        InvokeAsync(request, new HealingProviderCall(null, null), cancellationToken);

    /// <inheritdoc />
    public async Task<HealingLlmResult> InvokeAsync(
        HealingLlmRequest request, HealingProviderCall admitted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(admitted);

        // Without a price the call could not be charged, so it is not placed.
        var spec = catalog.SpecOf(request.Model)
            ?? throw new HealingLlmNotSentException("the model has no price in the catalog, so nothing was sent");
        var deadline = admitted.Deadline ?? time.GetUtcNow() + options.Value.ExchangeTimeout;
        var remaining = deadline - time.GetUtcNow();
        if (remaining <= TimeSpan.Zero)
        {
            throw new HealingLlmNotSentException("the call's deadline passed before it was sent");
        }

        var body = AnthropicRequestBody.Build(
            request,
            spec,
            Math.Min(admitted.MaxOutputTokens ?? options.Value.ReservedOutputTokens, spec.MaxOutputTokens));
        var sent = new Exchange(body, admitted.SessionId ?? RandomNumberGenerator.GetHexString(32, lowercase: true), admitted.Credential);

        using var expiry = new CancellationTokenSource(remaining, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, expiry.Token);
        try
        {
            var attempt = await SendAsync(sent, spec, linked.Token).ConfigureAwait(false);
            if (attempt.RetryAfter is { } wait && wait <= deadline - time.GetUtcNow() - ResendRoom)
            {
                await Task.Delay(wait, time, linked.Token).ConfigureAwait(false);
                attempt = await SendAsync(sent, spec, linked.Token).ConfigureAwait(false);
            }

            return attempt.Result;
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or HttpRequestException or JsonException)
        {
            // The caller cancelling is not a provider outcome and must not be recorded as one.
            cancellationToken.ThrowIfCancellationRequested();

            return expiry.IsCancellationRequested || exception is OperationCanceledException
                ? AnthropicOutcome.DeadlineReached
                : AnthropicOutcome.BillingUnknown;
        }
    }

    private async Task<AnthropicAttempt> SendAsync(Exchange exchange, AiModelSpec spec, CancellationToken cancellationToken)
    {
        using var message = Message(exchange);

        HttpResponseMessage response;
        try
        {
            // Headers only: the body is read as a stream under its own byte cap.
            response = await client
                .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException failure) when (failure.InnerException is HealingLlmNotSentException refused)
        {
            // The connection refused a non-public address; HttpClient wrapped it, but nothing was sent.
            throw refused;
        }
        catch (HttpRequestException failure) when (failure.HttpRequestError
            is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError)
        {
            throw new HealingLlmNotSentException("the provider could not be reached, so nothing was sent");
        }

        using (response)
        {
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return await AnthropicOutcome.RejectedAsync(response, time, cancellationToken).ConfigureAwait(false);
            }

            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                var answer = await AnthropicStreamReader.ReadAsync(stream, cancellationToken).ConfigureAwait(false);

                return new AnthropicAttempt(AnthropicOutcome.Answered(answer, spec));
            }
        }
    }

    // The whole request: what is not set here is not sent.
    private HttpRequestMessage Message(Exchange exchange)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, HealingLlmHttpClients.MessagesPath)
        {
            Content = new ReadOnlyMemoryContent(exchange.Body),
        };
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        message.Headers.TryAddWithoutValidation("anthropic-version", ApiVersion);
        message.Headers.TryAddWithoutValidation("user-agent", UserAgent);
        if (providerOptions.Value.SessionHeader?.Trim() is { Length: > 0 } session)
        {
            message.Headers.TryAddWithoutValidation(session, exchange.SessionId);
        }

        if (exchange.Credential is { } credential)
        {
            message.Options.Set(HealingLlmApiKeyHandler.CredentialKey, credential);
        }

        return message;
    }

    // What both sends of one call share.
    private sealed record Exchange(ReadOnlyMemory<byte> Body, string SessionId, HealingProviderCredential? Credential);
}
