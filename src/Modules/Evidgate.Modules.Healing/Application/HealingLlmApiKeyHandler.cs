using System.Net.Http.Headers;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// Presents the provider's key on every request, read from the secret provider at send time. The value never reaches the
/// options snapshot, a log line or an exception message: only the name of the secret is configuration.
/// </summary>
internal sealed class HealingLlmApiKeyHandler(ISecretProvider secrets, HealingProviderOptions options) : DelegatingHandler
{
    /// <summary>The key a call was admitted with, carried on its own request instead of the configured secret.</summary>
    internal static readonly HttpRequestOptionsKey<HealingProviderCredential> CredentialKey = new("evidgate.llm.credential");

    /// <summary>A header value cannot carry CR, LF or NUL: the serializer would throw an exception no caller maps.</summary>
    internal static bool IsPresentable(string? key) =>
        !string.IsNullOrWhiteSpace(key) && key.AsSpan().IndexOfAny('\r', '\n', '\0') < 0;

    /// <summary>
    /// The key as it can be presented now, or why it cannot; the fault names the configuration key and never the
    /// secret or its value. Read on every use, so a rotated key is used by the next call.
    /// </summary>
    internal static async ValueTask<(string? Key, string? Fault)> ReadKeyAsync(
        ISecretProvider secrets,
        HealingProviderOptions options,
        CancellationToken cancellationToken)
    {
        var secret = options.ApiKeySecret?.Trim();

        if (string.IsNullOrEmpty(secret))
        {
            // Unreachable once the boot validator has run; refusing keeps a composition that skipped it fail-closed.
            return (null, $"{HealingProviderKeys.ApiKeySecret} is unset, so no request may leave without a key");
        }

        string? key;
        try
        {
            key = await secrets.GetSecretAsync(secret, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The store's own message is not forwarded: it may name the secret or carry part of the value.
            return (null, $"the secret named in {HealingProviderKeys.ApiKeySecret} could not be read, so no request may leave");
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            return (null, $"the secret named in {HealingProviderKeys.ApiKeySecret} resolved to no value, so no request may leave");
        }

        return IsPresentable(key)
            ? (key, null)
            : (null, $"the secret named in {HealingProviderKeys.ApiKeySecret} carries a control character, so no request may leave");
    }

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var (key, fault) = request.Options.TryGetValue(CredentialKey, out var admitted)
            ? (admitted.Value, null)
            : await ReadKeyAsync(secrets, options, cancellationToken).ConfigureAwait(false);

        // Nothing is sent without a usable key: an unauthenticated request would leave the configured endpoint and be
        // recorded as a provider attempt.
        if (fault is not null)
        {
            throw new HealingLlmNotSentException(fault);
        }

        // One header, never both: a gateway that takes a bearer token and the provider's own API differ only here.
        if (options.SendsBearer)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        else
        {
            request.Headers.Remove(HealingProviderOptions.ApiKeyHeaderName);
            request.Headers.TryAddWithoutValidation(HealingProviderOptions.ApiKeyHeaderName, key);
        }

        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
