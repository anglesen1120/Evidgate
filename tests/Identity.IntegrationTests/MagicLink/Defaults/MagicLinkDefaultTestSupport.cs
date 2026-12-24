using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.Testing;
using Identity.IntegrationTests.Operators.Http;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Defaults;

/// <summary>The published platform default of e-mail sign-in and its operator-route helpers.</summary>
internal static class MagicLinkDefaultSetting
{
    internal const string Group = "signin.magic_link";
    internal const string DefaultEnabled = "default_enabled";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static string PublishJson(bool enabled) =>
        """{"fields":{"default_enabled":""" + (enabled ? "true" : "false") + "}}";

    internal static async Task<SettingsAnswer> PublishAsync(SettingsActor actor, bool enabled, string? ifMatch = null)
    {
        var expected = ifMatch ?? (await SettingsApi.ViewAsync(actor, Group)).ETag;
        return await SettingsApi.PublishAsync(actor, expected, PublishJson(enabled), Group);
    }

    internal static Task<bool> StoredDefaultAsync(DatabaseFixture database) =>
        SettingsDb.ScalarAsync<bool>(
            database,
            """
            select (r.new_values -> 'fields' ->> 'default_enabled')::boolean
              from public.platform_setting_current c
              join public.platform_setting_revision r on r.group_name = c.group_name and r.id = c.revision_id
             where c.group_name = 'signin.magic_link'
            """);
}

/// <summary>A member caller with a verified e-mail, published from the test-only request headers.</summary>
internal sealed class HeaderMemberAuthenticator : ICallerAuthenticator
{
    internal const string UserHeader = "X-Test-User";
    internal const string EmailHeader = "X-Test-Email";

    /// <inheritdoc />
    public ValueTask<AuthenticatedCaller?> AuthenticateAsync(ICallerRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (Guid.TryParse(request.Header(UserHeader), out var user))
        {
            var email = request.Header(EmailHeader);
            return ValueTask.FromResult<AuthenticatedCaller?>(
                new AuthenticatedCaller(RequestPrincipal.Member(user, string.IsNullOrEmpty(email) ? null : email)));
        }

        return ValueTask.FromResult<AuthenticatedCaller?>(null);
    }
}

/// <summary>One organization's answer on the customer routes: status, body, ETag.</summary>
internal sealed record OrganizationAnswer(HttpStatusCode Status, JsonElement Body, string? ETag);

/// <summary>Operator-host and organization-route helpers over one migrated database.</summary>
internal static class MagicLinkDefaultHttp
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static OperatorHttpTestHost StartOperatorHost(DatabaseFixture database)
    {
        var today = DateOnly
            .FromDateTime(DateTimeOffset.UtcNow.UtcDateTime)
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return new OperatorHttpTestHost(
            database,
            assuranceCheckedOn: today,
            clockStart: DateTimeOffset.UtcNow);
    }

    internal static async Task<(SettingsActor Actor, HttpClient Client)> SignInOperatorAsync(OperatorHttpTestHost host)
    {
        var subject = "magic-default-op-" + Guid.CreateVersion7().ToString("N");
        var (operatorClient, signed) = await OperatorHttpSupportHelpers.SignInOperatorAsync(host, subject);
        return (new SettingsActor(host, operatorClient, signed, subject), operatorClient);
    }

    internal static async Task SeedUserAsync(OperatorHttpTestHost host, Guid userId, string email) =>
        await host.ExecuteSuperuserSqlAsync(
            "set session_replication_role = replica; insert into public.\"user\" (id, email) values (@id, @email)",
            ("id", userId),
            ("email", email));

    internal static async Task<Guid> SeedOrganizationAsync(
        OperatorHttpTestHost host, bool magicLinkEnabled, string prefix)
    {
        var id = Guid.CreateVersion7();
        var slug = prefix + "-" + id.ToString("N")[^8..];
        await host.ExecuteSuperuserSqlAsync(
            """
            set session_replication_role = replica;
            insert into public.organization (id, name, slug, magic_link_enabled)
            values (@id, @name, @slug, @enabled)
            """,
            ("id", id), ("name", prefix), ("slug", slug), ("enabled", magicLinkEnabled));
        return id;
    }

    internal static async Task<Guid> CreateOrganizationAsync(
        HttpClient client, Guid userId, string email, string slug)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/orgs");
        AddMember(request, userId, email);
        request.Headers.Add("Idempotency-Key", Guid.CreateVersion7().ToString("N"));
        request.Content = new StringContent(
            $$"""{"name":{{JsonSerializer.Serialize(slug)}},"slug":{{JsonSerializer.Serialize(slug)}}}""",
            Encoding.UTF8,
            "application/json");

        using var response = await client.SendAsync(request, Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, body);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("id").GetGuid();
    }

    internal static async Task<OrganizationAnswer> ReadOrganizationAsync(
        HttpClient client, Guid userId, string email, Guid orgId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/v1/orgs/{orgId:D}");
        AddMember(request, userId, email);
        return await SendOrganizationAsync(client, request);
    }

    internal static async Task<OrganizationAnswer> PatchMagicLinkAsync(
        HttpClient client, Guid userId, string email, Guid orgId, string etag, bool enabled)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"/v1/orgs/{orgId:D}");
        AddMember(request, userId, email);
        request.Headers.TryAddWithoutValidation("If-Match", etag);
        request.Headers.Add("Idempotency-Key", Guid.CreateVersion7().ToString("N"));
        request.Content = new StringContent(
            $$"""{"magic_link_enabled":{{(enabled ? "true" : "false")}}}""",
            Encoding.UTF8,
            "application/json");
        return await SendOrganizationAsync(client, request);
    }

    internal static async Task<bool> OrganizationMagicLinkAsync(DatabaseFixture database, Guid orgId) =>
        await SettingsDb.ScalarAsync<bool>(
            database,
            "select magic_link_enabled from public.organization where id = @org",
            ("org", orgId));

    private static void AddMember(HttpRequestMessage request, Guid userId, string email)
    {
        request.Headers.Add(HeaderMemberAuthenticator.UserHeader, userId.ToString("D"));
        request.Headers.Add(HeaderMemberAuthenticator.EmailHeader, email);
    }

    private static async Task<OrganizationAnswer> SendOrganizationAsync(HttpClient client, HttpRequestMessage request)
    {
        using var response = await client.SendAsync(request, Token);
        var text = await response.Content.ReadAsStringAsync(Token);
        JsonElement body = default;
        if (!string.IsNullOrWhiteSpace(text))
        {
            using var document = JsonDocument.Parse(text);
            body = document.RootElement.Clone();
        }

        var etag = response.Headers.TryGetValues("ETag", out var values) ? values.FirstOrDefault() : null;
        return new OrganizationAnswer(response.StatusCode, body, etag);
    }
}
