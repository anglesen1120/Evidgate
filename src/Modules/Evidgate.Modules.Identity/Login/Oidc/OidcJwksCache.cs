using System.Text.Json;
using Evidgate.BuildingBlocks.Pipeline.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace Evidgate.Modules.Identity.Login.Oidc;

/// <summary>A published signing key and the <c>issuer</c> the provider's key document binds it to, when it names one.</summary>
/// <param name="Key">The RSA verification key.</param>
/// <param name="Issuer">The key's own <c>issuer</c> property (a template such as <c>{tenantid}</c> is left as published), or null.</param>
internal sealed record OidcSigningKey(SecurityKey Key, string? Issuer);

/// <summary>Source of an OIDC provider's ID-token signing keys. Production fetches the JWKS over https; a test serves a local keypair.</summary>
internal interface IOidcKeyProvider
{
    /// <summary>
    /// The key with the given <c>kid</c>, or null when the provider does not publish it. An unknown <c>kid</c>
    /// triggers at most one refetch of the document, and never more often than the configured minimum
    /// refresh interval, so a flood of random kids cannot turn this into an amplifier.
    /// </summary>
    /// <param name="keyId">The token header's <c>kid</c>.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <exception cref="HttpRequestException">
    /// The document could not be fetched — a transport error, a timeout of the client's resilience pipeline,
    /// or a document that cannot be used — and no earlier key set still answers for <paramref name="keyId"/>.
    /// A provider failure always surfaces as this one type, so no caller has to know which layer timed out.
    /// </exception>
    ValueTask<OidcSigningKey?> GetKeyAsync(string keyId, CancellationToken cancellationToken);
}

/// <summary>The part of a provider's options the JWKS cache reads.</summary>
/// <param name="Provider">Closed provider name used as the metric tag (<c>google</c>, <c>entra</c>).</param>
/// <param name="JwksUri">The key document; must stay on the provider's outbound allow-list.</param>
/// <param name="TtlSeconds">How long a fetched document is trusted without a refresh attempt.</param>
/// <param name="MinRefreshSeconds">The soonest an unknown <c>kid</c> may force another fetch.</param>
/// <param name="HttpTimeoutSeconds">Budget of one fetch attempt.</param>
/// <param name="MaxResponseBytes">Largest document body read.</param>
internal sealed record OidcJwksSettings(
    string Provider,
    string JwksUri,
    int TtlSeconds,
    int MinRefreshSeconds,
    int HttpTimeoutSeconds,
    int MaxResponseBytes);

/// <summary>
/// Fetches and caches an OIDC provider's ID-token signing keys: a TTL cache with single-flight refresh
/// (concurrent callers share one fetch), a forced refresh on an unknown <c>kid</c> bounded by the minimum
/// refresh interval, <see cref="TimeProvider"/>-driven expiry, a bounded response size and key count, and
/// RSA keys only. The class talks to the provider and nothing else, so it can never run inside a database
/// transaction.
/// </summary>
/// <remarks>
/// A fetch failure surfaces as <see cref="HttpRequestException"/> (the validator maps it to
/// <c>unavailable</c>/503) unless an earlier key set still answers for the requested <c>kid</c> within
/// <see cref="StaleGrace"/>: providers rotate keys rarely, and refusing a token whose key we already hold
/// would turn a JWKS outage into a login outage.
/// </remarks>
internal abstract partial class OidcJwksCache : IOidcKeyProvider, IDisposable
{
    /// <summary>Largest <c>kid</c> the cache looks up; a longer one is answered with null without a fetch.</summary>
    internal const int MaxKeyIdLength = 128;

    /// <summary>Largest number of keys a JWKS document may publish; a longer one is refused.</summary>
    internal const int MaxDocumentKeys = 64;

    /// <summary>Largest per-key <c>issuer</c> kept; a longer value is dropped so the key then matches no issuer.</summary>
    internal const int MaxKeyIssuerLength = 256;

    /// <summary>How long a key set we fetched before an outage keeps answering.</summary>
    internal static readonly TimeSpan StaleGrace = TimeSpan.FromHours(24);

    private readonly HttpClient _http;
    private readonly OidcJwksSettings _settings;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    // One immutable snapshot behind a volatile reference: a reader never sees a torn pair.
    private volatile Snapshot _snapshot = Snapshot.Empty;

    protected OidcJwksCache(HttpClient http, OidcJwksSettings settings, TimeProvider clock, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);

        _http = http;
        _settings = settings;
        _clock = clock;
        _logger = logger;
    }

    /// <inheritdoc />
    public async ValueTask<OidcSigningKey?> GetKeyAsync(string keyId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(keyId) || keyId.Length > MaxKeyIdLength)
        {
            return null;
        }

        var ttl = TimeSpan.FromSeconds(_settings.TtlSeconds);
        var minRefresh = TimeSpan.FromSeconds(_settings.MinRefreshSeconds);

        var now = _clock.GetUtcNow();
        var snapshot = _snapshot;
        if (now - snapshot.FetchedAt < ttl && snapshot.Keys.TryGetValue(keyId, out var cached))
        {
            return cached;
        }

        // Single flight: the first caller fetches, every other caller waits here and then reads the
        // snapshot it published. Because a fetch stamps LastAttemptAt, a second unknown kid inside the
        // minimum refresh window never starts another one — it fails closed instead.
        await _gate.WaitAsync(cancellationToken);
        try
        {
            now = _clock.GetUtcNow();
            snapshot = _snapshot;
            if (now - snapshot.FetchedAt < ttl && snapshot.Keys.TryGetValue(keyId, out var winner))
            {
                return winner;
            }

            if (now - snapshot.LastAttemptAt >= minRefresh)
            {
                // Stamp the attempt BEFORE awaiting the fetch: whatever ends it — the pipeline's timeout,
                // a transport error or cancellation — the minimum refresh window then applies, so a
                // hanging endpoint is not hit again by every waiter in turn.
                _snapshot = snapshot with { LastAttemptAt = now };

                try
                {
                    snapshot = await FetchAsync();
                    _snapshot = snapshot;
                    OidcLoginMetrics.JwksRefreshed(_settings.Provider, succeeded: true);

                    return snapshot.Keys.TryGetValue(keyId, out var fetched) ? fetched : null;
                }
                catch (Exception ex) when (OidcProviderFailure.IsUnavailable(ex, cancellationToken))
                {
                    var failedAt = _clock.GetUtcNow();
                    _snapshot = snapshot with { LastAttemptAt = failedAt, LastFailureAt = failedAt };
                    OidcLoginMetrics.JwksRefreshed(_settings.Provider, succeeded: false);
                    LogRefreshFailed(_settings.Provider);

                    if (snapshot.Keys.TryGetValue(keyId, out var held) && failedAt - snapshot.FetchedAt < StaleGrace)
                    {
                        return held;
                    }

                    // FetchAsync already normalized this to the one failure type the provider contract names.
                    throw;
                }
            }

            now = _clock.GetUtcNow();
            if (snapshot.Keys.TryGetValue(keyId, out var live) && now - snapshot.FetchedAt < StaleGrace)
            {
                return live;
            }

            // Throttled after a failure and holding nothing for this kid: the provider is unavailable,
            // not the token invalid, so the caller answers 503 instead of steering the user to a retry
            // that cannot work.
            if (_clock.GetUtcNow() - snapshot.LastFailureAt < minRefresh)
            {
                throw new HttpRequestException("no usable OIDC key set (the JWKS fetch is backing off)");
            }

            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _gate.Dispose();

        // The cache owns the client it was handed (the factory creates one per consumer): release it too so
        // no analyser has to guess which of the two fields is disposed.
        _http.Dispose();
    }

    /// <summary>
    /// Fetches the document and normalizes every provider failure to <see cref="HttpRequestException"/>, the
    /// one failure type <see cref="IOidcKeyProvider"/> documents.
    /// </summary>
    private async Task<Snapshot> FetchAsync()
    {
        try
        {
            return await FetchDocumentAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (OidcProviderFailure.IsUnavailable(ex, CancellationToken.None))
        {
            // A transport error, the pipeline's timeout (Polly's TimeoutRejectedException), the fetch's own
            // deadline or a document that cannot be parsed: all of them are the provider being unavailable.
            // The filter reads no caller token on purpose: the fetch already owns its budget, so any
            // cancellation here is a timeout of ours, not a caller leaving.
            if (ex is HttpRequestException)
            {
                // Already the documented type, and its message names what was wrong with the document.
                throw;
            }

            throw new HttpRequestException("the OIDC JWKS document could not be fetched", ex);
        }
    }

    private async Task<Snapshot> FetchDocumentAsync()
    {
        // The fetch is shared single-flight work, so it must NOT run under the first caller's request
        // token: one client disconnecting would cancel the document the other waiters are holding the gate
        // for. Each waiter already observed its own token on the gate above; this budget bounds the rest.
        using var timeout = new CancellationTokenSource();

        // A backstop above the client's own budget (per attempt plus one retry), never below it: a shorter
        // bound here would abort the pipeline before its per-attempt timeout and retry could run.
        timeout.CancelAfter(OidcHttpClients.JwksTotalTimeout(_settings.HttpTimeoutSeconds) + TimeSpan.FromSeconds(1));

        using var response = await _http
            .GetAsync(new Uri(_settings.JwksUri, UriKind.Absolute), HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException("the OIDC JWKS document could not be fetched");
        }

        var json = await BoundedHttpBody.ReadTextAsync(response.Content, _settings.MaxResponseBytes, timeout.Token).ConfigureAwait(false)
                   ?? throw new HttpRequestException("the OIDC JWKS document is unreasonably large");

        var keys = Parse(json);
        var at = _clock.GetUtcNow();

        return new Snapshot(keys, at, at, DateTimeOffset.MinValue);
    }

    /// <summary>Keys of a JWKS document, RSA only and keyed by <c>kid</c>; anything else in the document is ignored.</summary>
    private static Dictionary<string, OidcSigningKey> Parse(string json)
    {
        var set = new JsonWebKeySet(json);
        if (set.Keys.Count > MaxDocumentKeys)
        {
            throw new HttpRequestException("the OIDC JWKS document publishes too many keys");
        }

        var issuers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var published in set.Keys)
        {
            if (!string.IsNullOrEmpty(published.Kid) && KeyIssuer(published) is { } issuer)
            {
                issuers[published.Kid] = issuer;
            }
        }

        var keys = new Dictionary<string, OidcSigningKey>(StringComparer.Ordinal);
        foreach (var key in set.GetSigningKeys())
        {
            // Only RSA keys verify an RS256 ID token; an EC or symmetric entry in the document is never a candidate.
            if (key is RsaSecurityKey && !string.IsNullOrEmpty(key.KeyId) && key.KeyId.Length <= MaxKeyIdLength)
            {
                keys[key.KeyId] = new OidcSigningKey(key, issuers.GetValueOrDefault(key.KeyId));
            }
        }

        return keys;
    }

    /// <summary>The non-standard <c>issuer</c> member of a published key, when it is a bounded string.</summary>
    private static string? KeyIssuer(JsonWebKey key)
    {
        if (!key.AdditionalData.TryGetValue("issuer", out var value))
        {
            return null;
        }

        var text = value switch
        {
            string found => found,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
            _ => null,
        };

        return text is { Length: > 0 and <= MaxKeyIssuerLength } ? text : null;
    }

    [LoggerMessage(
        EventId = 2430,
        Level = LogLevel.Warning,
        Message = "OIDC JWKS fetch failed for {Provider}; a held key set still answers within the stale grace, otherwise the caller answers unavailable")]
    private partial void LogRefreshFailed(string provider);

    private sealed record Snapshot(Dictionary<string, OidcSigningKey> Keys, DateTimeOffset FetchedAt, DateTimeOffset LastAttemptAt, DateTimeOffset LastFailureAt)
    {
        public static readonly Snapshot Empty = new(new Dictionary<string, OidcSigningKey>(StringComparer.Ordinal), DateTimeOffset.MinValue, DateTimeOffset.MinValue, DateTimeOffset.MinValue);
    }
}
