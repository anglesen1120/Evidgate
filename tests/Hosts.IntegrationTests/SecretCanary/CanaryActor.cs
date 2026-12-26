namespace Hosts.IntegrationTests.SecretCanary;

/// <summary>A signed-in caller: the cookie pair a browser would hold, the XSRF header value and the origin it sends.</summary>
internal sealed class CanaryActor(
    HttpClient client,
    Guid userId,
    Guid? orgId,
    Guid? projectId,
    string sessionCookieName,
    string sessionCookieValue,
    string cookieHeaderRest,
    string xsrfToken,
    string origin)
{
    internal HttpClient Client { get; } = client;

    /// <summary>The <c>public."user"</c> id of a member, or the operator id of staff.</summary>
    internal Guid UserId { get; } = userId;

    internal Guid? OrgId { get; } = orgId;

    internal Guid? ProjectId { get; } = projectId;

    /// <summary>The session cookie value; the one secret a sign-in legitimately hands back.</summary>
    internal string SessionCookieValue { get; } = sessionCookieValue;

    /// <summary>The XSRF request token, sent as <c>X-XSRF-TOKEN</c> on every mutation.</summary>
    internal string XsrfToken { get; } = xsrfToken;

    internal string Origin { get; } = origin;

    /// <summary>Adds the cookies, the XSRF header and the origin the real browser sends.</summary>
    internal void Apply(HttpRequestMessage request)
    {
        request.Headers.TryAddWithoutValidation("Cookie", $"{sessionCookieName}={SessionCookieValue}; {cookieHeaderRest}");
        if (OrgId is { } org)
        {
            request.Headers.TryAddWithoutValidation("X-Evidgate-Org", org.ToString("D"));
        }

        if (request.Method != HttpMethod.Get && request.Method != HttpMethod.Head)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", Guid.CreateVersion7().ToString("D"));
            request.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", XsrfToken);
            request.Headers.TryAddWithoutValidation("Origin", Origin);
        }
    }
}
