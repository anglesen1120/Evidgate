using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Version history of a role profile through the routes: a create writes one identity and version 1, a changed save
/// appends exactly one, an identical save appends none, a revert appends a new version carrying the old content and
/// hash, and no route can rewrite or delete a version.
/// </summary>
/// <remarks>
/// Each assertion reads the stored row back from its columns and compares the receipt against an independently
/// computed RFC 8785 hash, so a response body cannot disagree with the database and pass.
/// </remarks>
[Trait("Category", "Docker")]
public sealed class RoleProfileVersionTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public RoleProfileVersionTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    {
        _fixture = fixture;
        _hosts = hosts;
    }

    /// <summary>A create writes one identity and version 1; the profile route answers the stored document with its tag.</summary>
    [Fact]
    public async Task Create_WritesOneIdentityAndVersion1()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var document = RoleProfileCalls.Document();
        var expectedHash = RoleProfileCalls.HashOf(document);

        var created = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(document, "Initial capture"));

        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        created.ETag.ShouldBe("\"1\"");
        created.Body.GetProperty("version_no").GetInt32().ShouldBe(1);
        created.Text("content_hash").ShouldBe(expectedHash);
        var id = created.Id();
        (await RoleProfileCalls.IdentityCountAsync(_fixture, world)).ShouldBe(1);
        (await RoleProfileCalls.VersionCountAsync(_fixture, world)).ShouldBe(1);

        var membership = await RoleProfileCalls.MembershipAsync(_fixture, world, world.User);
        var stored = await RoleProfileCalls.StoredAsync(_fixture, world, id, 1);
        JsonNode.DeepEquals(stored.Content, document).ShouldBeTrue("the stored document is the submitted document");
        stored.Retired.ShouldBeFalse();
        stored.ContentHash.ShouldBe(expectedHash);
        stored.AuthorMembershipId.ShouldBe(membership);
        stored.Reason.ShouldBe("Initial capture");

        var read = await RoleProfileCalls.GetAsync(world, world.ProfileUrl(id));

        read.Status.ShouldBe(HttpStatusCode.OK, read.ErrorMessage);
        read.ETag.ShouldBe("\"1\"");
        read.Body.GetProperty("id").GetGuid().ShouldBe(id);
        read.Body.GetProperty("version_no").GetInt32().ShouldBe(1);
        read.Text("content_hash").ShouldBe(expectedHash);
        read.Text("source").ShouldBe("custom");
        read.Body.GetProperty("retired").GetBoolean().ShouldBeFalse();
        read.Body.GetProperty("seed").ValueKind.ShouldBe(JsonValueKind.Null);
        read.Body.GetProperty("author_membership_id").GetGuid().ShouldBe(membership);
        read.Body.GetProperty("reason").GetString().ShouldBe("Initial capture");
        read.Body.GetProperty("created_at").GetString().ShouldNotBeNullOrWhiteSpace();
        JsonNode.DeepEquals(JsonNode.Parse(read.Body.GetProperty("content").GetRawText())!.AsObject(), document)
            .ShouldBeTrue("the stored read is the stored version");

        var exact = await RoleProfileCalls.GetAsync(world, world.ProfileUrl(id) + "?version_no=1");
        exact.Status.ShouldBe(HttpStatusCode.OK, exact.ErrorMessage);
        exact.ETag.ShouldBe("\"1\"");
    }

    /// <summary>A changed save appends exactly one version and leaves the earlier version readable unchanged.</summary>
    [Fact]
    public async Task ChangedSave_AppendsExactlyOneVersion()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var first = RoleProfileCalls.Document();
        var second = RoleProfileCalls.Document(name: "Release reviewer two", description: "Revised description");
        var id = await RoleProfileCalls.CreatedAsync(world, first);

        var saved = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(second, reason: "Tightened wording"), RoleProfileCalls.Tag(1));

        saved.Status.ShouldBe(HttpStatusCode.Created, saved.ErrorMessage);
        saved.ETag.ShouldBe("\"2\"");
        saved.Id().ShouldBe(id);
        saved.Body.GetProperty("version_no").GetInt32().ShouldBe(2);
        saved.Text("content_hash").ShouldBe(RoleProfileCalls.HashOf(second));
        (await RoleProfileCalls.IdentityCountAsync(_fixture, world)).ShouldBe(1, "a save never creates a second identity");
        (await RoleProfileCalls.VersionCountAsync(_fixture, world)).ShouldBe(2);

        var head = await RoleProfileCalls.GetAsync(world, world.ProfileUrl(id));
        head.Status.ShouldBe(HttpStatusCode.OK, head.ErrorMessage);
        head.ETag.ShouldBe("\"2\"");
        head.Body.GetProperty("version_no").GetInt32().ShouldBe(2);
        JsonNode.DeepEquals(JsonNode.Parse(head.Body.GetProperty("content").GetRawText())!.AsObject(), second).ShouldBeTrue();
        head.Body.GetProperty("reason").GetString().ShouldBe("Tightened wording");

        var old = await RoleProfileCalls.GetAsync(world, world.ProfileUrl(id) + "?version_no=1");
        old.Status.ShouldBe(HttpStatusCode.OK, old.ErrorMessage);
        old.ETag.ShouldBe("\"1\"");
        old.Text("content_hash").ShouldBe(RoleProfileCalls.HashOf(first));
        old.Body.GetProperty("reason").GetString().ShouldBeNull();
        JsonNode.DeepEquals(JsonNode.Parse(old.Body.GetProperty("content").GetRawText())!.AsObject(), first).ShouldBeTrue();
        JsonNode.DeepEquals((await RoleProfileCalls.StoredAsync(_fixture, world, id, 1)).Content, first).ShouldBeTrue();
    }

    /// <summary>An identical save against the head is a 200 receipt for the same version and appends nothing.</summary>
    [Fact]
    public async Task IdenticalSave_AppendsZeroVersions()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var document = RoleProfileCalls.Document();
        var id = await RoleProfileCalls.CreatedAsync(world, document);
        var auditsBefore = await RoleProfileCalls.AuditCountAsync(_fixture, world);

        var noop = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(document, reason: "Ignored on a no-op"), RoleProfileCalls.Tag(1));

        noop.Status.ShouldBe(HttpStatusCode.OK, noop.ErrorMessage);
        noop.ETag.ShouldBe("\"1\"");
        noop.Id().ShouldBe(id);
        noop.Body.GetProperty("version_no").GetInt32().ShouldBe(1);
        noop.Text("content_hash").ShouldBe(RoleProfileCalls.HashOf(document));
        (await RoleProfileCalls.IdentityCountAsync(_fixture, world)).ShouldBe(1);
        (await RoleProfileCalls.VersionCountAsync(_fixture, world)).ShouldBe(1);
        (await RoleProfileCalls.AuditCountAsync(_fixture, world)).ShouldBe(auditsBefore, "a no-op is not audited");
        var stored = await RoleProfileCalls.StoredAsync(_fixture, world, id, 1);
        stored.Reason.ShouldBeNull("the no-op reason is not stored");
    }

    /// <summary>Reverting to an earlier document appends a new version with the same content and hash.</summary>
    [Fact]
    public async Task Revert_AppendsNewVersion()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var original = RoleProfileCalls.Document();
        var id = await RoleProfileCalls.CreatedAsync(world, original);
        var changed = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "Changed")), RoleProfileCalls.Tag(1));
        changed.Status.ShouldBe(HttpStatusCode.Created, changed.ErrorMessage);

        var reverted = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(original, reason: "Roll back to the approved wording"), RoleProfileCalls.Tag(2));

        reverted.Status.ShouldBe(HttpStatusCode.Created, reverted.ErrorMessage);
        reverted.ETag.ShouldBe("\"3\"");
        reverted.Body.GetProperty("version_no").GetInt32().ShouldBe(3);
        reverted.Text("content_hash").ShouldBe(RoleProfileCalls.HashOf(original), "a revert repeats the original hash");
        (await RoleProfileCalls.VersionCountAsync(_fixture, world)).ShouldBe(3, "a revert is a new version, not a move of the head");

        var v1 = await RoleProfileCalls.StoredAsync(_fixture, world, id, 1);
        var v2 = await RoleProfileCalls.StoredAsync(_fixture, world, id, 2);
        var v3 = await RoleProfileCalls.StoredAsync(_fixture, world, id, 3);
        JsonNode.DeepEquals(v1.Content, original).ShouldBeTrue();
        v2.Content["name"]!.GetValue<string>().ShouldBe("Changed");
        JsonNode.DeepEquals(v3.Content, original).ShouldBeTrue();
        v3.ContentHash.ShouldBe(v1.ContentHash);
        v3.Reason.ShouldBe("Roll back to the approved wording");

        var old = await RoleProfileCalls.GetAsync(world, world.ProfileUrl(id) + "?version_no=2");
        old.Status.ShouldBe(HttpStatusCode.OK, old.ErrorMessage);
        old.Text("content_hash").ShouldBe(RoleProfileCalls.HashOf(RoleProfileCalls.Document(name: "Changed")));
    }

    /// <summary>Retirement is a typed version flag: retiring appends one version, the hash changes, repeating it is a no-op.</summary>
    [Fact]
    public async Task Retire_AppendsVersionWithNewHash_RepeatingIsNoOp()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var document = RoleProfileCalls.Document();
        var id = await RoleProfileCalls.CreatedAsync(world, document);
        var activeHash = RoleProfileCalls.HashOf(document, retired: false);

        var retired = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(document, retired: true, reason: "Superseded"), RoleProfileCalls.Tag(1));

        retired.Status.ShouldBe(HttpStatusCode.Created, retired.ErrorMessage);
        retired.ETag.ShouldBe("\"2\"");
        retired.Body.GetProperty("version_no").GetInt32().ShouldBe(2);
        var retiredHash = RoleProfileCalls.HashOf(document, retired: true);
        retiredHash.ShouldNotBe(activeHash, "the hash covers the retired flag");
        retired.Text("content_hash").ShouldBe(retiredHash);
        var stored = await RoleProfileCalls.StoredAsync(_fixture, world, id, 2);
        stored.Retired.ShouldBeTrue();
        stored.ContentHash.ShouldBe(retiredHash);

        var head = await RoleProfileCalls.GetAsync(world, world.ProfileUrl(id));
        head.Status.ShouldBe(HttpStatusCode.OK, head.ErrorMessage);
        head.ETag.ShouldBe("\"2\"");
        head.Body.GetProperty("retired").GetBoolean().ShouldBeTrue();

        var repeat = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(document, retired: true), RoleProfileCalls.Tag(2));

        repeat.Status.ShouldBe(HttpStatusCode.OK, "the same document and retired flag is a no-op");
        repeat.ETag.ShouldBe("\"2\"");
        repeat.Body.GetProperty("version_no").GetInt32().ShouldBe(2);
        repeat.Text("content_hash").ShouldBe(retiredHash);
        (await RoleProfileCalls.VersionCountAsync(_fixture, world)).ShouldBe(2);
    }

    /// <summary>No route accepts a mutation of a stored version: only GET is mapped on the history and version paths.</summary>
    [Fact]
    public async Task Versions_AreImmutableThroughTheApi()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var original = RoleProfileCalls.Document();
        var id = await RoleProfileCalls.CreatedAsync(world, original);
        var saved = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "Second")), RoleProfileCalls.Tag(1));
        saved.Status.ShouldBe(HttpStatusCode.Created, saved.ErrorMessage);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);
        HttpStatusCode[] refusedStatuses = [HttpStatusCode.MethodNotAllowed, HttpStatusCode.NotFound];

        var attempts = new (HttpMethod Method, string Url)[]
        {
            (HttpMethod.Post, world.VersionsUrl(id)),
            (HttpMethod.Put, world.VersionsUrl(id)),
            (HttpMethod.Delete, world.VersionsUrl(id)),
            (HttpMethod.Put, world.VersionsUrl(id) + "/1"),
            (HttpMethod.Delete, world.VersionsUrl(id) + "/1"),
            (HttpMethod.Delete, world.ProfileUrl(id)),
        };
        foreach (var (method, url) in attempts)
        {
            var answer = await RoleProfileCalls.SendAsync(world.Client, world.As, method, url, method == HttpMethod.Get ? null : "{}");
            refusedStatuses.ShouldContain(answer.Status, $"{method} {url} must not mutate a version");
        }

        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);
        var stored = await RoleProfileCalls.StoredAsync(_fixture, world, id, 1);
        JsonNode.DeepEquals(stored.Content, original).ShouldBeTrue("version 1 keeps its stored document after the attempts");

        var history = await RoleProfileCalls.GetAsync(world, world.VersionsUrl(id));
        history.Status.ShouldBe(HttpStatusCode.OK, history.ErrorMessage);
        RoleProfileCalls.Items(history).Select(item => item.GetProperty("version_no").GetInt32()).ShouldBe([2, 1]);
    }
}
