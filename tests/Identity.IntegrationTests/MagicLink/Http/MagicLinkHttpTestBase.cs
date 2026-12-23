using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Evidgate.Modules.Identity.Login.MagicLink;
using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Http;

/// <summary>
/// Shared arrangement of the magic-link HTTP suites: a private migrated database per case, owner-seeded
/// users/orgs/memberships, synthetic <c>example.test</c> addresses only, and the request/verify helpers.
/// </summary>
[Trait("Category", "Docker")]
public abstract class MagicLinkHttpTestBase : TenantTest
{
    protected const string RequestPath = "/v1/auth/magic-link/request";
    protected const string VerifyPath = "/v1/auth/magic-link/verify";
    protected const string MagicCookie = MagicLinkHttpHost.MagicCookieName;
    protected const string SessionCookie = MagicLinkHttpHost.SessionCookieName;
    protected const string PublicBaseUrl = MagicLinkHttpHost.PublicBaseUrl;
    protected const string UserAgent = "magic-link-http-tests/1.0";

    protected MagicLinkHttpTestBase(DatabaseFixture fixture)
        : base(fixture, DatabaseIsolation.Dedicated)
    {
    }

    /// <summary>Seeds one user through the owner seam.</summary>
    protected async Task<Guid> SeedUserAsync(string address, string status = "active", string? preferredLocale = "en")
    {
        var id = Guid.CreateVersion7();
        await Fixture.SeedAsync(
            """
            insert into public."user" (id, email, status, preferred_locale)
            values (@id, @email, @status, @locale)
            """,
            [("id", id), ("email", address), ("status", status), ("locale", (object?)preferredLocale ?? DBNull.Value)],
            Token);
        return id;
    }

    /// <summary>Seeds one organization with the switch and status the case needs.</summary>
    protected async Task<Guid> SeedOrgAsync(bool magicLinkEnabled = true, string status = "active")
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        await OwnerExecuteAsync(
            "update public.organization set magic_link_enabled = @enabled, status = @status where id = @org",
            [("enabled", magicLinkEnabled), ("status", status), ("org", org)]);
        return org;
    }

    /// <summary>Seeds one membership row.</summary>
    protected async Task<Guid> SeedMembershipAsync(Guid orgId, Guid userId, string status = "active")
    {
        var id = Guid.CreateVersion7();
        await Fixture.SeedAsync(
            """
            insert into public.membership (id, org_id, user_id, invited_email, status)
            values (@id, @org_id, @user_id, @email, @status)
            """,
            [
                ("id", id),
                ("org_id", orgId),
                ("user_id", userId),
                ("email", $"member-{id:N}@example.test"),
                ("status", status),
            ],
            Token);
        return id;
    }

    /// <summary>Seeds an active member of one enabled organization and returns (user, org).</summary>
    protected async Task<(Guid UserId, Guid OrgId)> SeedActiveMemberAsync(
        string? address = null,
        string? preferredLocale = "en")
    {
        var org = await SeedOrgAsync();
        var user = await SeedUserAsync(address ?? NewAddress("member"), preferredLocale: preferredLocale);
        await SeedMembershipAsync(org, user);
        return (user, org);
    }

    protected static string NewAddress(string label = "user") => $"{label}-{Guid.NewGuid():N}@example.test";

    /// <summary>The one-time token out of the link's URL fragment.</summary>
    private protected static string TokenOf(MagicLinkMail mail)
    {
        ArgumentNullException.ThrowIfNull(mail);
        var marker = mail.Link.IndexOf("#t=", StringComparison.Ordinal);
        marker.ShouldBeGreaterThanOrEqualTo(0);
        return mail.Link[(marker + 3)..];
    }

    /// <summary>POSTs one JSON body with the suite's user agent and optional cookie/origin.</summary>
    protected static async Task<HttpResponseMessage> PostJsonAsync(
        HttpClient client,
        string path,
        string json,
        string? cookie = null,
        string? origin = null,
        string mediaType = "application/json")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add("User-Agent", UserAgent);
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        request.Content = new StringContent(json, Encoding.UTF8);
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(mediaType);
        return await client.SendAsync(request, Token);
    }

    /// <summary>Requests one link for <paramref name="address"/>, optionally from a browser holding a cookie.</summary>
    protected static Task<HttpResponseMessage> RequestAsync(HttpClient client, string address, string? magicCookie = null) =>
        PostJsonAsync(
            client,
            RequestPath,
            $$"""{"email":"{{address}}"}""",
            magicCookie is null ? null : MagicCookie + "=" + magicCookie);

    /// <summary>Requests a link that must be sent, and returns its token and the browser secret.</summary>
    private protected static async Task<(string Token, string Cookie)> RequestLinkAsync(
        HttpClient client,
        CapturingMagicLinkMail mail,
        string address,
        string? magicCookie = null)
    {
        mail.Clear();
        using var response = await RequestAsync(client, address, magicCookie);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var cookie = MagicCookieValue(response);
        cookie.ShouldNotBeNullOrWhiteSpace();
        mail.Messages.Count.ShouldBeGreaterThan(0, "the seeded active member must receive a link");
        return (TokenOf(mail.Messages[^1]), cookie!);
    }

    /// <summary>A refusal body without the per-request id, so two answers can be compared member by member.</summary>
    protected static async Task<string> ComparableBodyAsync(HttpResponseMessage response)
    {
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!;
        body["error"]!.AsObject().Remove("request_id").ShouldBeTrue("every refusal carries a request id");
        return body.ToJsonString();
    }

    /// <summary>Verifies one token with an optional magic cookie.</summary>
    protected static Task<HttpResponseMessage> VerifyAsync(HttpClient client, string token, string? magicCookie = null) =>
        PostJsonAsync(
            client,
            VerifyPath,
            $$"""{"token":"{{token}}"}""",
            magicCookie is null ? null : MagicCookie + "=" + magicCookie);

    /// <summary>The magic cookie value of a request response, or null.</summary>
    protected static string? MagicCookieValue(HttpResponseMessage response) =>
        Identity.IntegrationTests.Sessions.Http.SessionTestHost.CookieValue(response, MagicCookie);

    /// <summary>The session cookie value of a verify response, or null.</summary>
    protected static string? SessionCookieValue(HttpResponseMessage response) =>
        Identity.IntegrationTests.Sessions.Http.SessionTestHost.CookieValue(response, SessionCookie);

    /// <summary>The error code of a refusal body, or null.</summary>
    protected static Task<string?> ErrorCodeAsync(HttpResponseMessage response) =>
        Identity.IntegrationTests.Sessions.Http.SessionTestHost.ErrorCodeAsync(response);

    /// <summary>Runs one owner-side statement (arranging or ageing rows).</summary>
    protected async Task OwnerExecuteAsync(string sql, IReadOnlyList<(string Name, object Value)> parameters)
    {
        await using var connection = new NpgsqlConnection(Fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(Token);
    }

    /// <summary>Counts rows with one owner-side scalar query.</summary>
    protected async Task<long> OwnerScalarAsync(string sql, IReadOnlyList<(string Name, object Value)>? parameters = null)
    {
        await using var connection = new NpgsqlConnection(Fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters ?? [])
        {
            command.Parameters.AddWithValue(name, value);
        }

        var scalar = await command.ExecuteScalarAsync(Token);
        return Convert.ToInt64(scalar, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Counts the session rows of one account.</summary>
    protected Task<long> SessionCountAsync(Guid userId) =>
        OwnerScalarAsync(
            "select count(*) from public.session where user_id = @user",
            [("user", userId)]);

    /// <summary>Counts the non-background SQL statements captured for one request.</summary>
    private protected static IReadOnlyList<string> CountedStatements(Identity.IntegrationTests.Sessions.Http.StatementLog log) =>
        [.. log.Snapshot().Where(statement =>
            !statement.Contains("platform_setting_effective", StringComparison.OrdinalIgnoreCase))];

    /// <summary>Asserts the magic cookie Set-Cookie has the contract's attributes and a full-length value.</summary>
    protected static void AssertMagicCookieShape(HttpResponseMessage response)
    {
        var header = response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.SingleOrDefault(value => value.StartsWith(MagicCookie + "=", StringComparison.Ordinal))
            : null;
        header.ShouldNotBeNull("the request route always sets the magic cookie");
        header.ShouldContain("httponly", Case.Insensitive);
        header.ShouldContain("secure", Case.Insensitive);
        header.ShouldContain("samesite=lax", Case.Insensitive);
        header.ShouldContain("path=/", Case.Insensitive);
        header.ShouldContain("max-age=900", Case.Insensitive);
        var value = MagicCookieValue(response);
        value.ShouldNotBeNullOrWhiteSpace();
        value!.Length.ShouldBe(43);
    }

    /// <summary>A refused verify issues no session, and deletes the magic cookie only when the link is spent (403).</summary>
    protected static void AssertVerifyRefused(HttpResponseMessage response, HttpStatusCode expected)
    {
        response.StatusCode.ShouldBe(expected);
        var cookies = response.Headers.TryGetValues("Set-Cookie", out var values) ? values.ToList() : [];
        cookies.Any(value => value.StartsWith(MagicCookie + "=", StringComparison.Ordinal))
            .ShouldBe(expected == HttpStatusCode.Forbidden, "only a spent link deletes the magic cookie");
        cookies.Any(value => value.StartsWith(SessionCookie + "=", StringComparison.Ordinal))
            .ShouldBeFalse("a refused verify issues no session cookie");
    }
}
