using System.Net;
using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The platform role-prompt template catalogue through its two routes: the list starts empty on a migrated database,
/// locale and output-kind filters narrow the seeded rows without ever returning the reviewed body, and a clone copies
/// the template's profile defaults into version 1 and records the seed identity on the profile.
/// </summary>
/// <remarks>
/// Each test runs on a dedicated migrated database and inserts its own catalogue rows as the database owner, because
/// the catalogue is platform-wide (not tenant data) and the application role only reads it.
/// </remarks>
[Trait("Category", "Docker")]
public sealed class RolePromptTemplateTests : IClassFixture<TenancyHostPool>
{
    private const string TemplatesUrl = "/v1/role-prompt-templates";
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public RolePromptTemplateTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    {
        _fixture = fixture;
        _hosts = hosts;
    }

    /// <summary>A migrated database's catalogue is empty; after an owner insert the template lists without its body.</summary>
    [Fact]
    public async Task List_IsEmptyByDefault_ThenShowsSeedWithoutBody()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts, database: database.Name);

        var empty = await RoleProfileCalls.GetAsync(world, TemplatesUrl);

        empty.Status.ShouldBe(HttpStatusCode.OK, empty.ErrorMessage);
        RoleProfileCalls.Items(empty).ShouldBeEmpty("the catalogue ships no placeholder rows");
        RoleProfileCalls.NextCursor(empty).ShouldBeNull();

        var defaults = RoleProfileCalls.Document(name: "Seeded defaults", language: "vi");
        var seed = await RoleProfileCalls.SeedTemplateAsync(
            _fixture, database.Name, "zeta-checklist", "checklist", "vi", defaults);

        var listed = await RoleProfileCalls.GetAsync(world, TemplatesUrl);

        listed.Status.ShouldBe(HttpStatusCode.OK, listed.ErrorMessage);
        var items = RoleProfileCalls.Items(listed);
        items.Count.ShouldBe(1);
        var item = items[0];
        item.GetProperty("id").GetGuid().ShouldBe(seed);
        item.GetProperty("seed_code").GetString().ShouldBe("zeta-checklist");
        item.GetProperty("seed_version").GetInt32().ShouldBe(1);
        item.GetProperty("output_kind").GetString().ShouldBe("checklist");
        item.GetProperty("locale").GetString().ShouldBe("vi");
        item.GetProperty("provenance").GetString().ShouldBe("test seed");
        item.GetProperty("content_hash").GetString().ShouldBe(RoleProfileCalls.HashOf(defaults));
        JsonNode.DeepEquals(JsonNode.Parse(item.GetProperty("profile_defaults").GetRawText())!.AsObject(), defaults)
            .ShouldBeTrue("profile_defaults is the stored defaults document");
        item.TryGetProperty("body", out _).ShouldBeFalse("the template response never carries the reviewed body");
        listed.Body.GetRawText().ShouldNotContain("Seed body text of zeta-checklist");
        RoleProfileCalls.NextCursor(listed).ShouldBeNull();
    }

    /// <summary>Locale and output-kind filters narrow the list; a closed value outside the filters is 422.</summary>
    [Fact]
    public async Task List_FiltersByLocaleAndOutputKind_InvalidFilterIs422()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts, database: database.Name);
        await RoleProfileCalls.SeedTemplateAsync(_fixture, database.Name, "zeta-en-checklist", "checklist", "en");
        await RoleProfileCalls.SeedTemplateAsync(_fixture, database.Name, "zeta-vi-checklist", "checklist", "vi");
        await RoleProfileCalls.SeedTemplateAsync(_fixture, database.Name, "zeta-en-case", "test_case", "en");
        await RoleProfileCalls.SeedTemplateAsync(_fixture, database.Name, "zeta-vi-case", "test_case", "vi");

        var all = await RoleProfileCalls.GetAsync(world, TemplatesUrl);
        all.Status.ShouldBe(HttpStatusCode.OK, all.ErrorMessage);
        RoleProfileCalls.Items(all).Count.ShouldBe(4);

        var vi = await RoleProfileCalls.GetAsync(world, TemplatesUrl + "?locale=vi");
        vi.Status.ShouldBe(HttpStatusCode.OK, vi.ErrorMessage);
        Codes(vi).ShouldBe(["zeta-vi-case", "zeta-vi-checklist"], ignoreOrder: true);

        var cases = await RoleProfileCalls.GetAsync(world, TemplatesUrl + "?output_kind=test_case");
        cases.Status.ShouldBe(HttpStatusCode.OK, cases.ErrorMessage);
        Codes(cases).ShouldBe(["zeta-en-case", "zeta-vi-case"], ignoreOrder: true);

        var both = await RoleProfileCalls.GetAsync(world, TemplatesUrl + "?locale=vi&output_kind=test_case");
        both.Status.ShouldBe(HttpStatusCode.OK, both.ErrorMessage);
        var bothItems = RoleProfileCalls.Items(both);
        bothItems.Count.ShouldBe(1);
        bothItems[0].GetProperty("seed_code").GetString().ShouldBe("zeta-vi-case");
        bothItems[0].TryGetProperty("body", out _).ShouldBeFalse();
        both.Body.GetRawText().ShouldNotContain("Seed body text of");

        var badLocale = await RoleProfileCalls.GetAsync(world, TemplatesUrl + "?locale=fr");
        ShouldRefuseQuery(badLocale, "locale");
        var badKind = await RoleProfileCalls.GetAsync(world, TemplatesUrl + "?output_kind=summary");
        ShouldRefuseQuery(badKind, "output_kind");
    }

    /// <summary>A clone copies the template defaults into version 1 and records the seed identity on the profile.</summary>
    [Fact]
    public async Task Clone_CopiesDefaults_AndRecordsSeedMetadata()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts, database: database.Name);
        var defaults = RoleProfileCalls.Document(
            name: "ZetaCloneDefaults",
            description: "ZetaSeedDescription",
            instructions: "ZetaSeedInstructions",
            language: "vi");
        var seed = await RoleProfileCalls.SeedTemplateAsync(
            _fixture, database.Name, "zeta-clone", "checklist", "vi", defaults);

        var created = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CloneBody(seed, 1));

        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        created.ETag.ShouldBe("\"1\"");
        created.Text("content_hash").ShouldBe(RoleProfileCalls.HashOf(defaults), "the clone carries the template's defaults as version 1");
        var id = created.Id();
        var read = await RoleProfileCalls.GetAsync(world, world.ProfileUrl(id));
        read.Status.ShouldBe(HttpStatusCode.OK, read.ErrorMessage);
        read.Text("source").ShouldBe("custom");
        JsonNode.DeepEquals(JsonNode.Parse(read.Body.GetProperty("content").GetRawText())!.AsObject(), defaults)
            .ShouldBeTrue("the cloned document equals the template's profile_defaults");
        var storedSeed = read.Body.GetProperty("seed");
        storedSeed.GetProperty("code").GetString().ShouldBe("zeta-clone");
        storedSeed.GetProperty("version").GetInt32().ShouldBe(1);
        storedSeed.GetProperty("output_kind").GetString().ShouldBe("checklist");
        storedSeed.GetProperty("locale").GetString().ShouldBe("vi");

        var audit = await RoleProfileCalls.LatestAuditAsync(_fixture, world, RoleProfileCalls.AuditCreate);
        audit.ObjectId.ShouldBe(id.ToString("D"));
        audit.Metadata.ShouldContain("zeta-clone", Case.Insensitive, "the create audit records the seed code");
        var auditText = await RoleProfileCalls.AuditTextAsync(_fixture, world);
        foreach (var sentinel in new[] { "ZetaCloneDefaults", "ZetaSeedDescription", "ZetaSeedInstructions" })
        {
            auditText.ShouldNotContain(sentinel, Case.Sensitive);
        }

        var edited = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "Edited clone", language: "vi")), RoleProfileCalls.Tag(1));

        edited.Status.ShouldBe(HttpStatusCode.Created, edited.ErrorMessage);
        edited.Body.GetProperty("version_no").GetInt32().ShouldBe(2);
        var head = await RoleProfileCalls.GetAsync(world, world.ProfileUrl(id));
        head.Body.GetProperty("seed").GetProperty("code").GetString().ShouldBe("zeta-clone", "the seed provenance stays on the edited profile");
    }

    /// <summary>An unknown template id or a wrong seed version is 422, invalid defaults are a server fault, and a valid clone succeeds.</summary>
    [Fact]
    public async Task Clone_UnknownSeedOrVersion_IsRefused_AndInvalidDefaultsIsServerFault()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts, database: database.Name);
        var good = await RoleProfileCalls.SeedTemplateAsync(_fixture, database.Name, "zeta-good", "test_case", "en");
        var invalidDefaults = RoleProfileCalls.Document(name: new string('a', 81));
        var invalid = await RoleProfileCalls.SeedTemplateAsync(
            _fixture, database.Name, "zeta-invalid", "test_case", "en", invalidDefaults);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var unknown = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CloneBody(Guid.CreateVersion7(), 1));
        ShouldRefuseSeed(unknown, "not_allowed_value");

        var wrongVersion = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CloneBody(good, 2));
        ShouldRefuseSeed(wrongVersion, "not_allowed_value");

        var badDefaults = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CloneBody(invalid, 1));
        badDefaults.Status.ShouldBe(HttpStatusCode.InternalServerError, "the stored seed defaults are not the caller's fault");
        badDefaults.ErrorCode.ShouldBe("internal_error");
        badDefaults.ErrorMessage.ShouldBe("internal error");
        badDefaults.Body.GetRawText().ShouldNotContain(new string('a', 81), Case.Sensitive, "the response echoes no seed text");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var accepted = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CloneBody(good, 1));
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
        (await RoleProfileCalls.IdentityCountAsync(_fixture, world)).ShouldBe(1);
    }

    private static IReadOnlyList<string?> Codes(ApiAnswer answer) =>
        [.. RoleProfileCalls.Items(answer).Select(item => item.GetProperty("seed_code").GetString())];

    private static void ShouldRefuseQuery(ApiAnswer answer, string member)
    {
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("request_invalid");
        RoleProfileCalls.Details(answer)
            .Any(detail => (detail.Path ?? string.Empty).TrimStart('/') == member)
            .ShouldBeTrue($"one detail names the '{member}' query member: {string.Join(", ", RoleProfileCalls.Details(answer))}");
    }

    private static void ShouldRefuseSeed(ApiAnswer answer, string reason)
    {
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("request_invalid");
        RoleProfileCalls.Details(answer)
            .Any(detail => (detail.Path ?? string.Empty).StartsWith("/clone_seed", StringComparison.Ordinal) && detail.Reason == reason)
            .ShouldBeTrue($"one detail under /clone_seed carries '{reason}': {string.Join(", ", RoleProfileCalls.Details(answer))}");
    }
}
