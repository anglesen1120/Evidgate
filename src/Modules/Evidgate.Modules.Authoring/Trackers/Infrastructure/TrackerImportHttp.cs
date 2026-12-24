using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>What the import sources share about HTTP: the guarded handler chain and the throttle wait.</summary>
internal static class TrackerImportHttp
{
    /// <summary>The longest one page read may take, headers and body.</summary>
    internal static readonly TimeSpan PageDeadline = TimeSpan.FromSeconds(30);

    private const int MaxTokenLength = 4096;

    private static readonly TimeSpan MinRetryAfter = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gives a typed import client redirects off, no cookies and the fixed-host allowlist, the same chain as the OAuth
    /// client. The client timeout covers the headers; <see cref="PageDeadline"/> bounds the body as well.
    /// </summary>
    /// <param name="builder">The typed client's builder.</param>
    internal static IHttpClientBuilder AddGuardedTrackerHandlers(this IHttpClientBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.TryAddTransient<TrackerOutboundAllowlistHandler>();
        return builder
            .ConfigureHttpClient(client => client.Timeout = PageDeadline)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            })
            .AddHttpMessageHandler<TrackerOutboundAllowlistHandler>();
    }

    /// <summary>
    /// The provider's <c>Retry-After</c> (seconds or a date) with a one-second floor and no upper clamp: the run only waits
    /// when the whole value fits before its deadline. Five seconds when the header is absent or unreadable.
    /// </summary>
    /// <param name="headers">The 429 response headers.</param>
    /// <param name="clock">The clock a date value is measured against.</param>
    internal static TimeSpan RetryAfter(HttpResponseHeaders headers, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(clock);

        var wait = headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - clock.GetUtcNow(),
            _ => DefaultRetryAfter,
        };
        return wait < MinRetryAfter ? MinRetryAfter : wait;
    }

    /// <summary>A digest of a token for in-memory equality checks, so a source never keeps the token itself.</summary>
    /// <param name="token">The access token.</param>
    /// <summary>A token that cannot be a header value is refused before the framework would quote it.</summary>
    internal static bool IsUsableToken(string token) =>
        token.Length is > 0 and <= MaxTokenLength && token.All(c => c is > ' ' and < '\u007f');

    internal static string TokenFingerprint(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
