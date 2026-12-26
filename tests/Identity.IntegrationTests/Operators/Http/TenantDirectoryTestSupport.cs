using System.Globalization;
using System.Net;
using System.Text.Json;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>One parsed directory answer: status, JSON root and the raw body text.</summary>
internal sealed record DirectoryAnswer(HttpStatusCode Status, JsonElement Root, string Body)
{
    internal string? ErrorCode =>
        Root.TryGetProperty("error", out var error) && error.TryGetProperty("code", out var code)
            ? code.GetString()
            : null;

    internal JsonElement FirstErrorDetail => Root.GetProperty("error").GetProperty("details")[0];

    internal string[] ItemIds =>
        [.. Root.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()!)];

    internal string[] ItemStatuses =>
        [.. Root.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("status").GetString()!)];

    internal string? NextCursor =>
        Root.GetProperty("next_cursor").ValueKind == JsonValueKind.Null
            ? null
            : Root.GetProperty("next_cursor").GetString();
}

/// <summary>One row of the platform audit chain written by the directory read.</summary>
internal sealed record DirectoryAuditRow(
    Guid Actor, Guid OperatorId, int PageLimit, int RowCount, string? RequestId, string Json);

/// <summary>Seeding, request and audit helpers shared by the organization-directory tests.</summary>
internal static class TenantDirectoryTestSupport
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static OperatorHttpTestHost CreateHost(
        DatabaseFixture fixture,
        bool tenantSurface = false,
        bool includeAssurance = true,
        DateTimeOffset? clockStart = null,
        DateOnly? assuranceCheckedOn = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var extra = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Operator:DataConnectionString"] = fixture.OperatorConnectionString,
        };
        return new OperatorHttpTestHost(
            fixture,
            extraConfiguration: extra,
            includeAssurance: includeAssurance,
            tenantSurface: tenantSurface,
            clockStart: clockStart,
            assuranceCheckedOn: assuranceCheckedOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "2026-10-20",
            configureServices: configureServices);
    }

    internal static async Task SeedOrganizationAsync(
        OperatorHttpTestHost host,
        Guid id,
        string name,
        string slug,
        string[] domains,
        string status = "active")
    {
        await host.ExecuteOwnerSqlAsync(
            """
            insert into public.organization (id, name, slug, allowed_email_domains, status)
            values (@id, @name, @slug, @domains, @status)
            """,
            ("id", id), ("name", name), ("slug", slug), ("domains", domains), ("status", status));
    }

    /// <summary>One active member of <paramref name="org"/>, so the organization has a contact address to leak.</summary>
    internal static async Task SeedContactAsync(OperatorHttpTestHost host, Guid org, string email) =>
        await host.ExecuteOwnerSqlAsync(
            """
            insert into public."user" (id, email) values (@user, @email);
            insert into public.membership (id, org_id, user_id, invited_email, status)
            values (@id, @org, @user, @email, 'active')
            """,
            ("user", Guid.CreateVersion7()), ("id", Guid.CreateVersion7()), ("org", org), ("email", email));

    /// <summary>One stored evidence file in a project of <paramref name="org"/> with a chosen file name.</summary>
    internal static async Task SeedEvidenceAsync(OperatorHttpTestHost host, Guid org, string fileName) =>
        await host.ExecuteOwnerSqlAsync(
            """
            insert into public.artifact
                (id, org_id, project_id, kind, object_key, media_type, checksum, sensitivity, scan_state, state,
                 bytes, owner_credential_id, file_name)
            select @id, p.org_id, p.id, 'requirement_document',
                   'org/' || p.org_id::text || '/project/' || p.id::text || '/input/' || @id::text,
                   'application/pdf', 'sha256:' || repeat('d', 64), 'sensitive', 'clean', 'ready', 512,
                   'user:' || @id::text, @file
              from public.project p
             where p.org_id = @org
             limit 1
            """,
            ("id", Guid.CreateVersion7()), ("org", org), ("file", fileName));

    internal static async Task SeedProjectAsync(OperatorHttpTestHost host, Guid org, string name, string slug) =>
        await host.ExecuteOwnerSqlAsync(
            "insert into public.project (id, org_id, name, slug) values (@id, @org, @name, @slug)",
            ("id", Guid.CreateVersion7()), ("org", org), ("name", name), ("slug", slug));

    internal static async Task<DirectoryAnswer> GetOrgsAsync(
        HttpClient client,
        SignedInOperator signed,
        string query = "",
        string? requestId = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/internal/operator/orgs" + query);
        request.Headers.Add("Cookie", signed.CookieHeader);
        if (requestId is not null)
        {
            request.Headers.Add("X-Request-Id", requestId);
        }

        using var response = await client.SendAsync(request, Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        return new DirectoryAnswer(response.StatusCode, JsonDocument.Parse(body).RootElement.Clone(), body);
    }

    internal static async Task<IReadOnlyList<DirectoryAuditRow>> DirectoryAuditRowsAsync(
        DatabaseFixture fixture,
        Guid operatorId)
    {
        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            select actor, operator_id, page_limit, row_count, request_id, row_to_json(a)::text
              from public.platform_operator_audit a
             where action = 'organization_directory.read' and operator_id = @operator
             order by created_at, page_limit, row_count
            """;
        command.Parameters.AddWithValue("operator", operatorId);
        var rows = new List<DirectoryAuditRow>();
        await using var reader = await command.ExecuteReaderAsync(Token);
        while (await reader.ReadAsync(Token))
        {
            var requestId = await reader.IsDBNullAsync(4, Token) ? null : reader.GetString(4);
            rows.Add(new DirectoryAuditRow(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetInt32(2),
                reader.GetInt32(3),
                requestId,
                reader.GetString(5)));
        }

        return rows;
    }

    internal static async Task<long> DirectoryAuditCountAsync(DatabaseFixture fixture)
    {
        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "select count(*) from public.platform_operator_audit where action = 'organization_directory.read'";
        return (long)(await command.ExecuteScalarAsync(Token))!;
    }

    /// <summary>Asserts the two response keys of an exact page answer and returns its items.</summary>
    internal static JsonElement AssertDirectoryPageShape(DirectoryAnswer answer)
    {
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        answer.Root.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)
            .ShouldBe(["items", "next_cursor"]);
        foreach (var item in answer.Root.GetProperty("items").EnumerateArray())
        {
            item.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)
                .ShouldBe(["id", "self_signed_up", "status"]);
        }

        return answer.Root.GetProperty("items");
    }
}
