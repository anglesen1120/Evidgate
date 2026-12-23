using System.Buffers;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Notifications.Contracts;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Notifications.Email;

/// <summary>
/// The Resend adapter: one bounded POST to a fixed host, no redirect, no cookie, no logger. The key is read from the
/// secret store per send and only presented as a bearer header; the provider is never called while mail is off.
/// </summary>
internal sealed class ResendEmailSender : IEmailSender
{
    /// <summary>The one destination every send goes to.</summary>
    internal const string EndpointUrl = "https://api.resend.com/emails";

    /// <summary>The most of a response body this adapter ever reads.</summary>
    internal const int MaxResponseBytes = 16 * 1024;

    /// <summary>The whole attempt's budget, headers and body.</summary>
    internal static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The longest one response body read may take when a client's own timeout does not cover it.</summary>
    internal static readonly TimeSpan DefaultResponseReadTimeout = TimeSpan.FromSeconds(10);

    private const string ProviderNotConfigured = "provider_not_configured";
    private const string ProviderTimeout = "provider_timeout";
    private const string ProviderUnreachable = "provider_unreachable";
    private const string ProviderResponseUnreadable = "provider_response_unreadable";

    private static readonly Uri Endpoint = new(EndpointUrl, UriKind.Absolute);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly HttpClient _http;
    private readonly ISecretProvider _secrets;
    private readonly IOptions<NotificationOptions> _options;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _responseReadTimeout;

    public ResendEmailSender(
        HttpClient http,
        ISecretProvider secrets,
        IOptions<NotificationOptions> options,
        TimeProvider clock)
        : this(http, secrets, options, clock, DefaultResponseReadTimeout)
    {
    }

    internal ResendEmailSender(
        HttpClient http,
        ISecretProvider secrets,
        IOptions<NotificationOptions> options,
        TimeProvider clock,
        TimeSpan responseReadTimeout)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(
            responseReadTimeout,
            TimeSpan.Zero,
            nameof(responseReadTimeout));

        _http = http;
        _secrets = secrets;
        _options = options;
        _clock = clock;
        _responseReadTimeout = responseReadTimeout;
    }

    /// <summary>
    /// Whether <paramref name="uri"/> is the pinned Resend host over https on its default port. The tracker and OIDC
    /// guards are module-internal, so this keeps the few checks the fixed endpoint needs.
    /// </summary>
    internal static bool IsPinnedDestination(Uri? uri) =>
        uri is not null
        && uri.IsAbsoluteUri
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && uri.UserInfo.Length == 0
        && string.Equals(uri.IdnHost, "api.resend.com", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public async Task<EmailSendResult> SendAsync(
        EmailMessage message,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        cancellationToken.ThrowIfCancellationRequested();

        var (from, key, refusal) = await AdmitAsync(message, idempotencyKey, cancellationToken)
            .ConfigureAwait(false);
        if (refusal is not null)
        {
            return refusal;
        }

        if (!IsPinnedDestination(Endpoint))
        {
            return Permanent("destination_refused");
        }

        using var request = BuildRequest(from!, key!, idempotencyKey, message);
        HttpResponseMessage response;
        try
        {
            response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Retryable(ProviderTimeout);
        }
        catch (HttpRequestException)
        {
            return Retryable(ProviderUnreachable);
        }
        catch (IOException)
        {
            return Retryable(ProviderUnreachable);
        }

        using (response)
        {
            return await InterpretAsync(response, cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask<(string? From, string? Key, EmailSendResult? Failure)> AdmitAsync(
        EmailMessage message,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var options = _options.Value;
        if (!options.EmailEnabled)
        {
            return (null, null, Retryable("mail_disabled"));
        }

        var from = options.From?.Trim();
        if (string.IsNullOrEmpty(from) || ContainsControlOrSeparator(from))
        {
            return (null, null, Retryable(ProviderNotConfigured));
        }

        if (!IsBareRecipient(message.Recipient))
        {
            return (null, null, Permanent("invalid_recipient"));
        }

        if (string.IsNullOrWhiteSpace(message.Subject) || ContainsControlOrSeparator(message.Subject))
        {
            return (null, null, Permanent("invalid_subject"));
        }

        if (!IsIdempotencyKey(idempotencyKey))
        {
            return (null, null, Permanent("invalid_idempotency_key"));
        }

        var (key, keyFailure) = await ReadKeyAsync(cancellationToken).ConfigureAwait(false);
        return keyFailure is not null ? (null, null, keyFailure) : (from, key, null);
    }

    private static HttpRequestMessage BuildRequest(
        string from,
        string key,
        string idempotencyKey,
        EmailMessage message)
    {
        var payload = new SendPayload(
            from,
            [message.Recipient],
            message.Subject,
            message.Text,
            message.Html);
        var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };

        var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        return request;
    }

    private async ValueTask<(string? Key, EmailSendResult? Failure)> ReadKeyAsync(CancellationToken cancellationToken)
    {
        string? key;
        try
        {
            key = await _secrets.GetSecretAsync(SecretNames.ResendApiKey, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return (null, Retryable(ProviderNotConfigured));
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not OutOfMemoryException)
        {
            return (null, Retryable(ProviderNotConfigured));
        }

        if (string.IsNullOrEmpty(key) || !IsVisibleAscii(key))
        {
            return (null, Retryable(ProviderNotConfigured));
        }

        return (key, null);
    }

    private async ValueTask<EmailSendResult> InterpretAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var status = (int)response.StatusCode;
        if (status is >= 200 and < 300)
        {
            var body = await ReadBoundedAsync(response, cancellationToken).ConfigureAwait(false);
            if (body.Status != BodyRead.Complete)
            {
                return BodyFailure(body.Status);
            }

            var providerId = ReadProviderId(body.Bytes);
            return providerId is null
                ? Retryable(ProviderResponseUnreadable)
                : new EmailSendResult(EmailSendOutcome.Sent, ProviderMessageId: providerId);
        }

        var retryAfter = RetryAfter(response);
        if (status == 409)
        {
            var body = await ReadBoundedAsync(response, cancellationToken).ConfigureAwait(false);
            if (body.Status is BodyRead.TimedOut or BodyRead.Unreachable)
            {
                return Retryable(body.Status == BodyRead.TimedOut ? ProviderTimeout : ProviderUnreachable);
            }

            var errorName = body.Status == BodyRead.Complete ? ReadErrorName(body.Bytes) : null;
            return errorName == "concurrent_idempotent_requests"
                ? new EmailSendResult(
                    EmailSendOutcome.Retryable,
                    ErrorCode: "provider_conflict_retry",
                    RetryAfter: retryAfter)
                : new EmailSendResult(EmailSendOutcome.Permanent, ErrorCode: "provider_rejected_409");
        }

        if (status is 408 or 425 or 429 || status is >= 500 and <= 599)
        {
            return new EmailSendResult(
                EmailSendOutcome.Retryable,
                ErrorCode: string.Create(CultureInfo.InvariantCulture, $"provider_retryable_{status}"),
                RetryAfter: retryAfter);
        }

        return new EmailSendResult(
            EmailSendOutcome.Permanent,
            ErrorCode: string.Create(CultureInfo.InvariantCulture, $"provider_rejected_{status}"));
    }

    private async ValueTask<BodyResult> ReadBoundedAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_responseReadTimeout);
        try
        {
            using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            var rented = ArrayPool<byte>.Shared.Rent(8192);
            try
            {
                using var collected = new MemoryStream();
                while (true)
                {
                    var read = await stream
                        .ReadAsync(rented.AsMemory(0, rented.Length), timeout.Token)
                        .ConfigureAwait(false);
                    if (read == 0)
                    {
                        return new BodyResult(collected.ToArray(), BodyRead.Complete);
                    }

                    if (collected.Length + read > MaxResponseBytes)
                    {
                        return new BodyResult(null, BodyRead.TooLarge);
                    }

                    await collected.WriteAsync(rented.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new BodyResult(null, BodyRead.TimedOut);
        }
        catch (HttpRequestException)
        {
            return new BodyResult(null, BodyRead.Unreachable);
        }
        catch (IOException)
        {
            return new BodyResult(null, BodyRead.Unreachable);
        }
    }

    private TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header is null)
        {
            return null;
        }

        if (header.Delta is { } delta)
        {
            return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        }

        if (header.Date is { } date)
        {
            var wait = date - _clock.GetUtcNow();
            return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        }

        return null;
    }

    private static string? ReadProviderId(byte[]? body)
    {
        if (body is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("id", out var idElement)
                || idElement.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var id = idElement.GetString();
            return string.IsNullOrEmpty(id) ? null : id;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ReadErrorName(byte[]? body)
    {
        if (body is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (root.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
            {
                return name.GetString();
            }

            return root.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("name", out name)
                && name.ValueKind == JsonValueKind.String
                ? name.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static EmailSendResult BodyFailure(BodyRead status) => status switch
    {
        BodyRead.TimedOut => Retryable(ProviderTimeout),
        BodyRead.Unreachable => Retryable(ProviderUnreachable),
        _ => Retryable(ProviderResponseUnreadable),
    };

    private static bool IsBareRecipient(string? recipient)
    {
        if (string.IsNullOrEmpty(recipient) || ContainsControlOrSeparator(recipient))
        {
            return false;
        }

        foreach (var character in recipient)
        {
            if (char.IsWhiteSpace(character))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ContainsControlOrSeparator(string value)
    {
        foreach (var rune in value.EnumerateRunes())
        {
            if (Rune.IsControl(rune))
            {
                return true;
            }

            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsIdempotencyKey(string? value) =>
        value is { Length: > 0 and <= 256 } && IsVisibleAscii(value);

    private static bool IsVisibleAscii(string value)
    {
        foreach (var character in value)
        {
            if (character is < '!' or > '~')
            {
                return false;
            }
        }

        return true;
    }

    private static EmailSendResult Retryable(string errorCode, TimeSpan? retryAfter = null) =>
        new(EmailSendOutcome.Retryable, ErrorCode: errorCode, RetryAfter: retryAfter);

    private static EmailSendResult Permanent(string errorCode) =>
        new(EmailSendOutcome.Permanent, ErrorCode: errorCode);

    private enum BodyRead
    {
        Complete,
        TooLarge,
        TimedOut,
        Unreachable,
    }

    private readonly record struct BodyResult(byte[]? Bytes, BodyRead Status);

    private sealed record SendPayload(
        [property: JsonPropertyName("from")] string From,
        [property: JsonPropertyName("to")] string[] To,
        [property: JsonPropertyName("subject")] string Subject,
        [property: JsonPropertyName("text")] string Text,
        [property: JsonPropertyName("html")] string Html);
}
