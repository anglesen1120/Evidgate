// The secret-shape rule on the fixture write path: a secret-shaped key, body pointer or seed version is refused with
// a field pointer, is never echoed and writes nothing; the accepted names (paths, UUIDs, hashes) still store.
#pragma warning disable CA1861
using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class FixtureApiTests
{
    private const string SecretSlug = "0123456789abcdef0123456789abcdef";
    private const string GitHubToken = "ghp_" + "abcdefghijklmnopqrstuvwxyz0123456789";
    private const string Hex40 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Hex64 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private static (Dictionary<string, object?> Body, string Field, string Value) SecretFixtureBody(string field)
    {
        var body = Body("orders");
        var value = field switch
        {
            "fixture_key" => SecretSlug,
            "body_ref" => "fixtures/catalog/" + GitHubToken + ".sql",
            "seed_version" => GitHubToken,
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        body[field] = value;

        return (body, "/" + field, value);
    }

    [Theory]
    [InlineData("fixture_key")]
    [InlineData("body_ref")]
    [InlineData("seed_version")]
    public async Task Create_WithASecretShapedField_422SecretValueRejected_StoresNothing(string field)
    {
        await using var world = await StartAsync();
        var (body, pointer, value) = SecretFixtureBody(field);

        var answer = await CreateAsync(world, body);

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("secret_value_rejected");
        answer.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == pointer && detail.GetProperty("reason").GetString() == "secret_value");
        answer.Body.GetRawText().ShouldNotContain(value, Case.Insensitive);
        (await FixtureCountAsync(world)).ShouldBe(0);
        (await _fixture.ScalarAsync<long>(world.Database, $"select count(*) from public.fixture_revision where org_id = '{world.Org:D}'")).ShouldBe(0);
        (await AuditRowsWithValueAsync(world, value)).ShouldBe(0, "the refused value never reaches an audit row");
    }

    [Theory]
    [InlineData("body_ref")]
    [InlineData("seed_version")]
    public async Task Append_WithASecretShapedField_422SecretValueRejected_StoresNothing(string field)
    {
        await using var world = await StartAsync();
        var fixtureId = await CreateFixtureAsync(world, "orders");
        var body = field == "body_ref"
            ? RevisionBody(bodyRef: "fixtures/catalog/" + GitHubToken + ".sql")
            : RevisionBody(seedVersion: GitHubToken);
        var value = field == "body_ref" ? "fixtures/catalog/" + GitHubToken + ".sql" : GitHubToken;

        var answer = await AppendAsync(world, fixtureId, body);

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("secret_value_rejected");
        answer.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/" + field && detail.GetProperty("reason").GetString() == "secret_value");
        answer.Body.GetRawText().ShouldNotContain(value, Case.Insensitive);
        (await RevisionCountAsync(world, fixtureId)).ShouldBe(1);
        (await AuditRowsWithValueAsync(world, value)).ShouldBe(0, "the refused value never reaches an audit row");
    }

    [Fact]
    public async Task Create_WithASecretShapedFieldInAForeignProject_404NotFound()
    {
        await using var world = await StartAsync(slug: "owner");
        await using var rival = await StartAsync(slug: "rival");
        var (body, _, value) = SecretFixtureBody("seed_version");

        var answer = await CreateAsync(world, body, caller: rival.Admin);

        answer.Status.ShouldBe(HttpStatusCode.NotFound, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("not_found");
        answer.Body.GetRawText().ShouldNotContain(value, Case.Insensitive);
        (await FixtureCountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task Append_WithASecretShapedFieldToAForeignFixture_404NotFound()
    {
        await using var world = await StartAsync(slug: "owner");
        await using var rival = await StartAsync(slug: "rival");
        var fixtureId = await CreateFixtureAsync(world, "orders");

        var answer = await AppendAsync(world, fixtureId, RevisionBody(seedVersion: GitHubToken), caller: rival.Admin);

        answer.Status.ShouldBe(HttpStatusCode.NotFound, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("not_found");
        (await RevisionCountAsync(world, fixtureId)).ShouldBe(1);
    }

    [Theory]
    [InlineData("orders", "v1", "fixtures/catalog/users.seed.sql")]
    [InlineData(Hex40, "v1", "fixtures/catalog/users.seed.sql")]
    [InlineData("orders", Hex40, "fixtures/catalog/users.seed.sql")]
    [InlineData("orders", Hex64, "fixtures/catalog/users.seed.sql")]
    [InlineData("orders", "0190f3a2-7b1c-7a4e-9d2b-3c4f5a6b7c8d", "fixtures/catalog/users.seed.sql")]
    [InlineData("orders", "${{ secrets.NAME }}", "fixtures/catalog/users.seed.sql")]
    [InlineData("orders", "secret:NAME", "fixtures/catalog/users.seed.sql")]
    [InlineData("orders", "${{ secrets.API_TOKEN }}", "fixtures/catalog/users.seed.sql")]
    [InlineData("orders", "seed-" + Hex40, "fixtures/oauth/access_token.json")]
    [InlineData("orders", "v1", "0190f3a2-7b1c-7a4e-9d2b-3c4f5a6b7c8d")]
    [InlineData("orders", "v1", "fixtures/catalog/" + Hex40 + ".sql")]
    public async Task Create_WithAnAcceptedName_201AndStored(string key, string seedVersion, string bodyRef)
    {
        await using var world = await StartAsync();

        var answer = await CreateAsync(world, Body(key, seedVersion: seedVersion, bodyRef: bodyRef));

        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        var stored = await StoredHeadAsync(world, answer.Id("fixture_id"));
        stored.GetProperty("seed_version").GetString().ShouldBe(seedVersion);
        stored.GetProperty("body_ref").GetString().ShouldBe(bodyRef);
    }

    [Fact]
    public async Task Append_AnExistingFixtureWhoseStoredKeyLooksSecret_IsNotRechecked()
    {
        await using var world = await StartAsync();
        var fixtureId = Guid.CreateVersion7();
        var owner = _fixture.OwnerConnectionString(world.Database);
        await FixtureSeed.AcceptedAsync(owner, world.Org, FixtureSeed.FixtureRow(fixtureId, world.Org, world.Project, SecretSlug));
        await FixtureSeed.AcceptedAsync(
            owner,
            world.Org,
            FixtureSeed.RevisionRow(Guid.CreateVersion7(), world.Org, world.Project, fixtureId, SecretSlug, 1, seedVersion: "v1", bodyRef: "fixtures/catalog/users.seed.sql"));

        var answer = await AppendAsync(world, fixtureId, RevisionBody(seedVersion: "v2", bodyRef: "fixtures/catalog/users.seed.sql"));

        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        answer.Text("fixture_key").ShouldBe(SecretSlug);
        (await RevisionCountAsync(world, fixtureId)).ShouldBe(2, "an append checks only the revision it stores");
    }

    private Task<long> AuditRowsWithValueAsync(World world, string value) =>
        _fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.audit_log a where a.org_id = '{world.Org:D}' and strpos(to_jsonb(a)::text, '{value}') > 0");
}
