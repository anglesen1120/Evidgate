using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Evidgate.Testing;
using Npgsql;
using NpgsqlTypes;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.OperatorHttpSupportHelpers;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// The usage:read scope of a support request: alone it names no project, mixed with project:read or
/// billing:write it names 1..100 projects, and the SQL function enforces the same rule on direct callers.
/// </summary>
[Trait("Category", "Docker")]
public sealed class OperatorSupportGrantUsageScopeTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task UsageReadAlone_WithProjectIds_IsRefusedAndFilesNoGrant()
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "scope-alone-with");
        var project = await SeedProjectAsync(host, org, "scope-alone-with-project");
        var (client, signed) = await SignInOperatorAsync(host);

        var answer = await OperatorUsageWorld.FileScopesAsync(client, signed, org, ["usage:read"], [project]);

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.Body);
        answer.ErrorCode.ShouldBe("request_invalid");
        using var document = JsonDocument.Parse(answer.Body);
        var detail = document.RootElement.GetProperty("error").GetProperty("details")[0];
        detail.GetProperty("path").GetString().ShouldBe("/project_ids");
        detail.GetProperty("reason").GetString().ShouldBe("out_of_range");
        (await GrantCountAsync(host, org)).ShouldBe(0L);
    }

    [Fact]
    public async Task UsageReadAlone_WithoutProjects_IsFiled()
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "scope-alone");
        await SeedProjectAsync(host, org, "scope-alone-project");
        var (client, signed) = await SignInOperatorAsync(host);

        var omitted = await OperatorUsageWorld.FileScopesAsync(client, signed, org, ["usage:read"], null);
        var empty = await OperatorUsageWorld.FileScopesAsync(client, signed, org, ["usage:read"], []);

        omitted.Status.ShouldBe(HttpStatusCode.Created, omitted.Body);
        omitted.GrantId.ShouldNotBeNull();
        empty.Status.ShouldBe(HttpStatusCode.Created, empty.Body);
        empty.GrantId.ShouldNotBe(omitted.GrantId);
        (await OperatorUsageWorld.OwnerScalarAsync<long>(
            """
            select count(*) from public.support_grant
             where org_id = @org and scopes = array['usage:read'] and cardinality(project_ids) = 0
            """, host, ("org", org))).ShouldBe(2L);
    }

    [Theory]
    [InlineData("usage:read,project:read")]
    [InlineData("usage:read,billing:write")]
    public async Task UsageReadMixedWithAnotherScope_RequiresOneToHundredProjects(string joined)
    {
        var scopes = joined.Split(',');
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "scope-mixed-" + scopes[1][..4]);
        var project = await SeedProjectAsync(host, org, "scope-mixed-project");
        var (client, signed) = await SignInOperatorAsync(host);
        var many = Enumerable.Range(0, 101).Select(_ => Guid.CreateVersion7()).ToArray();

        foreach (var refused in new Guid[]?[] { null, [], many })
        {
            var answer = await OperatorUsageWorld.FileScopesAsync(client, signed, org, scopes, refused);
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.Body);
            answer.ErrorCode.ShouldBe("request_invalid");
            using var document = JsonDocument.Parse(answer.Body);
            var detail = document.RootElement.GetProperty("error").GetProperty("details")[0];
            detail.GetProperty("path").GetString().ShouldBe("/project_ids");
            detail.GetProperty("reason").GetString().ShouldBe("out_of_range");
        }

        (await GrantCountAsync(host, org)).ShouldBe(0L);
        var filed = await OperatorUsageWorld.FileScopesAsync(client, signed, org, scopes, [project]);
        filed.Status.ShouldBe(HttpStatusCode.Created, filed.Body);
        filed.GrantId.ShouldNotBeNull();
        (await GrantCountAsync(host, org)).ShouldBe(1L);
    }

    [Fact]
    public async Task ProjectReadAloneAndOtherScopes_KeepTheirBounds()
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "scope-other");
        var project = await SeedProjectAsync(host, org, "scope-other-project");
        var (client, signed) = await SignInOperatorAsync(host);

        var noProject = await OperatorUsageWorld.FileScopesAsync(client, signed, org, ["project:read"], []);
        noProject.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, noProject.Body);
        noProject.ErrorCode.ShouldBe("request_invalid");

        var badScope = await OperatorUsageWorld.FileScopesAsync(client, signed, org, ["usage:write"], []);
        badScope.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, badScope.Body);
        badScope.ErrorCode.ShouldBe("scope_not_allowed");

        var mixedBad = await OperatorUsageWorld.FileScopesAsync(client, signed, org, ["usage:read", "case:read"], [project]);
        mixedBad.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, mixedBad.Body);
        mixedBad.ErrorCode.ShouldBe("scope_not_allowed");

        var filed = await OperatorUsageWorld.FileScopesAsync(client, signed, org, ["project:read"], [project]);
        filed.Status.ShouldBe(HttpStatusCode.Created, filed.Body);
        (await GrantCountAsync(host, org)).ShouldBe(1L);
    }

    [Fact]
    public async Task ApprovedUsageReadGrant_OpensTheUsageRoute()
    {
        using var world = await OperatorUsageWorld.CreateAsync(fixture, "scope-e2e");
        await world.SeedCounterAsync(null, "results", 21m, 100m);
        var grant = await world.FileAndApproveAsync(["usage:read"], null);

        var answer = await world.ReadUsageAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        var results = answer.Json.GetProperty("metrics").EnumerateArray()
            .Single(metric => metric.GetProperty("metric").GetString() == "results");
        UsageJson.Number(results, "used").ShouldBe(21m);
        UsageJson.Number(results, "limit").ShouldBe(100m);
        UsageJson.Text(results, "limit_source").ShouldBe("own");
        (await world.UsageReadAuditAsync(grant)).ShouldBe(1L);
    }

    [Fact]
    public async Task SupportGrantFile_UsageReadAlone_FilesWithoutProjectsAndRefusesNullOrProject()
    {
        var (org, project) = await SeedOrgProjectAsync("sql-alone");
        var (operatorId, hash) = await SeedOperatorSessionAsync();
        var filed = await FileSqlAsync(hash, org, ["usage:read"], []);

        filed.Outcome.ShouldBe("filed");
        filed.GrantId.ShouldNotBeNull();
        var stored = await StoredGrantAsync(filed.GrantId!.Value);
        stored.Scopes.ShouldBe(["usage:read"]);
        stored.Projects.ShouldBeEmpty();

        (await SqlErrorAsync(hash, org, ["usage:read"], null)).SqlState.ShouldBe("22023");
        (await SqlErrorAsync(hash, org, ["usage:read"], [project])).SqlState.ShouldBe("22023");
        (await GrantCountForOrgAsync(org)).ShouldBe(1L);
        (await StoredOperatorAsync(filed.GrantId!.Value)).ShouldBe(operatorId);
    }

    [Theory]
    [InlineData("usage:read,project:read")]
    [InlineData("usage:read,billing:write")]
    public async Task SupportGrantFile_MixedUsageRead_RequiresOneToHundredProjects(string joined)
    {
        var scopes = joined.Split(',');
        var (org, project) = await SeedOrgProjectAsync("sql-mixed-" + scopes[1][..4]);
        var (_, hash) = await SeedOperatorSessionAsync();
        var many = Enumerable.Range(0, 101).Select(_ => Guid.CreateVersion7()).ToArray();

        (await SqlErrorAsync(hash, org, scopes, [])).SqlState.ShouldBe("22023");
        (await SqlErrorAsync(hash, org, scopes, null)).SqlState.ShouldBe("22023");
        (await SqlErrorAsync(hash, org, scopes, many)).SqlState.ShouldBe("22023");
        (await GrantCountForOrgAsync(org)).ShouldBe(0L);

        var filed = await FileSqlAsync(hash, org, scopes, [project]);
        filed.Outcome.ShouldBe("filed");
        var stored = await StoredGrantAsync(filed.GrantId!.Value);
        stored.Scopes.ShouldBe(scopes);
        stored.Projects.ShouldBe([project]);
    }

    [Fact]
    public async Task SupportGrantFile_UnknownOrgAndInvalidScopes_KeepTheirAnswers()
    {
        var (org, _) = await SeedOrgProjectAsync("sql-unknown");
        var (_, hash) = await SeedOperatorSessionAsync();

        var unknown = await FileSqlAsync(hash, Guid.CreateVersion7(), ["usage:read"], []);
        unknown.Outcome.ShouldBe("target_unknown");
        unknown.GrantId.ShouldBeNull();

        (await SqlErrorAsync(hash, org, ["usage:write"], [])).SqlState.ShouldBe("22023");
        (await SqlErrorAsync(hash, org, ["project:read"], [])).SqlState.ShouldBe("22023");
        (await GrantCountForOrgAsync(org)).ShouldBe(0L);

        var projectPositive = await FileSqlAsync(hash, org, ["project:read"], [await ProjectOfOrgAsync(org)]);
        projectPositive.Outcome.ShouldBe("filed");
    }

    private sealed record SqlOutcome(string Outcome, Guid? GrantId);

    private sealed record StoredGrant(string[] Scopes, Guid[] Projects);

    private static async Task<long> GrantCountAsync(OperatorHttpTestHost host, Guid org) =>
        await OperatorUsageWorld.OwnerScalarAsync<long>(
            "select count(*) from public.support_grant where org_id = @org", host, ("org", org));

    private async Task<long> GrantCountForOrgAsync(Guid org)
    {
        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = "select count(*) from public.support_grant where org_id = @org";
        command.Parameters.AddWithValue("org", org);
        return (long)(await command.ExecuteScalarAsync(Token))!;
    }

    private async Task<Guid> ProjectOfOrgAsync(Guid org)
    {
        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = "select id from public.project where org_id = @org limit 1";
        command.Parameters.AddWithValue("org", org);
        return (Guid)(await command.ExecuteScalarAsync(Token))!;
    }

    private async Task<StoredGrant> StoredGrantAsync(Guid grantId)
    {
        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = "select scopes, project_ids from public.support_grant where id = @id";
        command.Parameters.AddWithValue("id", grantId);
        await using var reader = await command.ExecuteReaderAsync(Token);
        (await reader.ReadAsync(Token)).ShouldBeTrue();
        return new StoredGrant(
            await reader.GetFieldValueAsync<string[]>(0, Token),
            await reader.GetFieldValueAsync<Guid[]>(1, Token));
    }

    private async Task<Guid> StoredOperatorAsync(Guid grantId)
    {
        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = "select operator_user_id from public.support_grant where id = @id";
        command.Parameters.AddWithValue("id", grantId);
        return (Guid)(await command.ExecuteScalarAsync(Token))!;
    }

    private async Task<PostgresException> SqlErrorAsync(
        byte[] hash, Guid org, string[] scopes, Guid[]? projects) =>
        await Should.ThrowAsync<PostgresException>(
            () => FileSqlAsync(hash, org, scopes, projects));

    private async Task<SqlOutcome> FileSqlAsync(
        byte[] hash, Guid org, string[] scopes, Guid[]? projects)
    {
        await using var connection = new NpgsqlConnection(fixture.OperatorAuthConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            select outcome, grant_id
              from evidgate.support_grant_file(
                   @hashes, @org, @scopes, @projects, 'investigate a usage question',
                   now() + interval '1 hour', @key, decode(repeat('00', 32), 'hex'), null::text, null::text)
            """;
        command.Parameters.Add(new NpgsqlParameter("hashes", NpgsqlDbType.Array | NpgsqlDbType.Bytea)
        {
            Value = new[] { hash },
        });
        command.Parameters.AddWithValue("org", org);
        command.Parameters.Add(new NpgsqlParameter("scopes", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = scopes,
        });
        command.Parameters.Add(new NpgsqlParameter("projects", NpgsqlDbType.Array | NpgsqlDbType.Uuid)
        {
            Value = projects is null ? DBNull.Value : projects,
        });
        command.Parameters.AddWithValue("key", Guid.CreateVersion7().ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(Token);
        (await reader.ReadAsync(Token)).ShouldBeTrue();
        var outcome = reader.GetString(0);
        return new SqlOutcome(outcome, await reader.IsDBNullAsync(1, Token) ? null : reader.GetGuid(1));
    }

    private async Task<(Guid Org, Guid Project)> SeedOrgProjectAsync(string prefix)
    {
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var suffix = org.ToString("N")[^8..];
        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            insert into public.organization (id, name, slug) values (@org, @name, @slug);
            insert into public.project (id, org_id, name, slug, case_prefix)
            values (@project, @org, @pname, @pslug, 'P' || upper(right(@project::text, 4)));
            """;
        command.Parameters.AddWithValue("org", org);
        command.Parameters.AddWithValue("name", prefix);
        command.Parameters.AddWithValue("slug", prefix + "-" + suffix);
        command.Parameters.AddWithValue("project", project);
        command.Parameters.AddWithValue("pname", prefix + "-project");
        command.Parameters.AddWithValue("pslug", "p-" + prefix + "-" + suffix);
        await command.ExecuteNonQueryAsync(Token);
        return (org, project);
    }

    private async Task<(Guid OperatorId, byte[] Hash)> SeedOperatorSessionAsync()
    {
        var operatorId = Guid.CreateVersion7();
        var hash = RandomNumberGenerator.GetBytes(32);
        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            insert into public.platform_operator (id, issuer, subject)
            values (@operator, 'https://accounts.google.com', @subject);
            insert into public.platform_operator_session
              (id, operator_id, token_hash, idle_expires_at, absolute_expires_at)
            values (uuidv7(), @operator, @hash, now() + interval '1 hour', now() + interval '2 hours');
            """;
        command.Parameters.AddWithValue("operator", operatorId);
        command.Parameters.AddWithValue("subject", "sql-op-" + operatorId.ToString("N")[..12]);
        command.Parameters.Add(new NpgsqlParameter("hash", NpgsqlDbType.Bytea) { Value = hash });
        await command.ExecuteNonQueryAsync(Token);
        return (operatorId, hash);
    }
}
