using System.Net.Http.Headers;
using System.Text.Json;

namespace Evidgate.Modules.Notifications.Email;

/// <summary>What the provider's domain list says about one sender domain.</summary>
internal enum ResendDomainVerdict
{
    Verified,
    Unverified,
    SendOnlyKey,
    InvalidCredential,
    NotVerified,
    TimedOut,
}

/// <summary>
/// One bounded, authenticated list request to the pinned provider host that sends nothing. Only a 200 whose list
/// names the sender domain as verified is an acceptance; a 401 named <c>restricted_api_key</c> is a send-only key
/// that cannot show its domains, so it is refused with its own reason. Nothing the provider answers is logged.
/// </summary>
internal sealed class ResendDomainProbe(IHttpClientFactory clients)
{
    internal const string HttpClientName = "ResendDomainProbe";

    internal const string EndpointUrl = "https://api.resend.com/domains?limit=100";

    internal const int MaxResponseBytes = 256 * 1024;

    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private const string RestrictedKeyName = "restricted_api_key";

    private static readonly Uri Endpoint = new(EndpointUrl, UriKind.Absolute);

    internal async ValueTask<ResendDomainVerdict> ProbeAsync(
        string apiKey, string domain, CancellationToken cancellationToken)
    {
        if (!ResendEmailSender.IsPinnedDestination(Endpoint))
        {
            return ResendDomainVerdict.NotVerified;
        }

        using var http = clients.CreateClient(HttpClientName);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            using var response = await http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                .ConfigureAwait(false);

            return await VerdictAsync(response, domain, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ResendDomainVerdict.TimedOut;
        }
        catch (HttpRequestException)
        {
            return ResendDomainVerdict.NotVerified;
        }
        catch (IOException)
        {
            return ResendDomainVerdict.NotVerified;
        }
    }

    private static async ValueTask<ResendDomainVerdict> VerdictAsync(
        HttpResponseMessage response, string domain, CancellationToken cancellationToken)
    {
        var status = (int)response.StatusCode;
        if (status == 401)
        {
            var denied = await ReadAsync(response, cancellationToken).ConfigureAwait(false);
            return denied.Status switch
            {
                BodyRead.TimedOut => ResendDomainVerdict.TimedOut,
                BodyRead.Complete when ResendEmailSender.ReadErrorName(denied.Bytes) == RestrictedKeyName =>
                    ResendDomainVerdict.SendOnlyKey,
                _ => ResendDomainVerdict.InvalidCredential,
            };
        }

        if (status is 400 or 403)
        {
            return ResendDomainVerdict.InvalidCredential;
        }

        if (status != 200)
        {
            return ResendDomainVerdict.NotVerified;
        }

        var body = await ReadAsync(response, cancellationToken).ConfigureAwait(false);
        return body.Status switch
        {
            BodyRead.TimedOut => ResendDomainVerdict.TimedOut,
            BodyRead.Complete => Classify(body.Bytes, domain),
            _ => ResendDomainVerdict.NotVerified,
        };
    }

    private static ValueTask<BodyResult> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken) =>
        ProviderResponseRead.ReadBoundedAsync(response, MaxResponseBytes, Timeout, cancellationToken);

    private static ResendDomainVerdict Classify(byte[]? bytes, string domain)
    {
        if (bytes is null)
        {
            return ResendDomainVerdict.NotVerified;
        }

        try
        {
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Array)
            {
                return ResendDomainVerdict.NotVerified;
            }

            var hasMore = false;
            if (root.TryGetProperty("has_more", out var more))
            {
                if (more.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return ResendDomainVerdict.NotVerified;
                }

                hasMore = more.GetBoolean();
            }

            foreach (var entry in data.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object
                    || !entry.TryGetProperty("name", out var name)
                    || name.ValueKind != JsonValueKind.String
                    || !entry.TryGetProperty("status", out var status)
                    || status.ValueKind != JsonValueKind.String)
                {
                    return ResendDomainVerdict.NotVerified;
                }

                if (string.Equals(name.GetString(), domain, StringComparison.OrdinalIgnoreCase))
                {
                    return string.Equals(status.GetString(), "verified", StringComparison.OrdinalIgnoreCase)
                        ? ResendDomainVerdict.Verified
                        : ResendDomainVerdict.Unverified;
                }
            }

            return hasMore ? ResendDomainVerdict.NotVerified : ResendDomainVerdict.Unverified;
        }
        catch (JsonException)
        {
            return ResendDomainVerdict.NotVerified;
        }
    }
}
