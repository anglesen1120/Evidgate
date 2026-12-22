using System.Net;
using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The request edge: the 32 KiB body cap refused before parsing, unknown members, mutually exclusive content and
/// clone_seed, closed document shape, duplicate members, lone surrogates and NUL characters, missing idempotency key,
/// and the required/invalid <c>If-Match</c> and <c>retired</c> preconditions. Every refusal stores nothing.
/// </summary>
/// <remarks>
/// The raw-JSON cases go through the same transport with body text, because a serialised <c>JsonObject</c> cannot
/// express a duplicate member or a lone surrogate. Each theory keeps one accepted control call that succeeds after
/// the refusal.
/// </remarks>
[Trait("Category", "Docker")]
public sealed class RoleProfilePayloadTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public RoleProfilePayloadTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    {
        _fixture = fixture;
        _hosts = hosts;
    }

    /// <summary>A body over 32 KiB is refused with 413 <c>payload_too_large</c> before parsing, on create and save.</summary>
    [Fact]
    public async Task OversizedBody_Is413_OnCreateAndSave()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);
        var oversized = RoleProfileCalls.CreateBody(RoleProfileCalls.Document(description: new string('a', 40_000))).ToJsonString();
        oversized.Length.ShouldBeGreaterThan(32 * 1024);

        var refusedCreate = await RoleProfileCalls.SendAsync(
            world.Client, world.As, HttpMethod.Post, world.Profiles, oversized);

        refusedCreate.Status.ShouldBe(HttpStatusCode.RequestEntityTooLarge, refusedCreate.ErrorMessage);
        refusedCreate.ErrorCode.ShouldBe("payload_too_large");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var id = await RoleProfileCalls.CreatedAsync(world);
        var beforeSave = await RoleProfileCalls.CountsAsync(_fixture, world);
        var oversizedSave = RoleProfileCalls.SaveBody(RoleProfileCalls.Document(description: new string('a', 40_000))).ToJsonString();

        var refusedSave = await RoleProfileCalls.SendAsync(
            world.Client, world.As, HttpMethod.Put, world.ProfileUrl(id), oversizedSave, RoleProfileCalls.Tag(1));

        refusedSave.Status.ShouldBe(HttpStatusCode.RequestEntityTooLarge, refusedSave.ErrorMessage);
        refusedSave.ErrorCode.ShouldBe("payload_too_large");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, beforeSave);
    }

    /// <summary>A member outside the closed request objects is refused under its own pointer, create and save alike.</summary>
    [Theory]
    [InlineData("root")]
    [InlineData("content")]
    [InlineData("clone_seed")]
    [InlineData("save-root")]
    [InlineData("save-content")]
    public async Task UnknownMember_IsRefusedUnderItsPointer(string placement)
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var isSave = placement.StartsWith("save-", StringComparison.Ordinal);
        Guid? id = isSave ? await RoleProfileCalls.CreatedAsync(world) : null;
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);
        var body = placement switch
        {
            "root" => WithExtra(RoleProfileCalls.CreateBody(RoleProfileCalls.Document()), "/unexpected"),
            "content" => RoleProfileCalls.CreateBody(WithExtra(RoleProfileCalls.Document(), "/unexpected")),
            "clone_seed" => WithExtra(
                new JsonObject { ["clone_seed"] = new JsonObject { ["id"] = Guid.NewGuid(), ["seed_version"] = 1 } },
                "/clone_seed/unexpected"),
            "save-root" => WithExtra(RoleProfileCalls.SaveBody(RoleProfileCalls.Document()), "/unexpected"),
            _ => RoleProfileCalls.SaveBody(WithExtra(RoleProfileCalls.Document(), "/unexpected")),
        };

        var refused = id is null
            ? await RoleProfileCalls.CreateAsync(world, body)
            : await RoleProfileCalls.SaveAsync(world, id.Value, body, RoleProfileCalls.Tag(1));

        var expectedPath = placement.Contains("content", StringComparison.Ordinal) ? "/content/unexpected"
            : placement == "clone_seed" ? "/clone_seed/unexpected" : "/unexpected";
        RoleProfileCalls.ShouldRefuse(refused, expectedPath, "unknown_field");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var accepted = id is null
            ? await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document("Control")))
            : await RoleProfileCalls.SaveAsync(world, id.Value, RoleProfileCalls.SaveBody(RoleProfileCalls.Document("Control")), RoleProfileCalls.Tag(1));
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
    }

    /// <summary>Create names exactly one of content or clone_seed: neither is required, both invalid.</summary>
    [Fact]
    public async Task ContentAndCloneSeed_NeitherRequired_BothInvalid()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var neither = await RoleProfileCalls.CreateAsync(world, new JsonObject());
        RoleProfileCalls.ShouldRefuse(neither, "/content", "required");

        var both = new JsonObject
        {
            ["content"] = RoleProfileCalls.Document(),
            ["clone_seed"] = new JsonObject { ["id"] = Guid.NewGuid(), ["seed_version"] = 1 },
        };
        var bothRefused = await RoleProfileCalls.CreateAsync(world, both);
        RoleProfileCalls.ShouldRefuse(bothRefused, "/content", "invalid");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var accepted = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document()));
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
    }

    /// <summary>A malformed clone_seed object is refused member by member.</summary>
    [Theory]
    [InlineData("not-object", "/clone_seed", "invalid")]
    [InlineData("missing-id", "/clone_seed/id", "required")]
    [InlineData("bad-id", "/clone_seed/id", "invalid")]
    [InlineData("missing-version", "/clone_seed/seed_version", "required")]
    [InlineData("zero-version", "/clone_seed/seed_version", "invalid")]
    [InlineData("string-version", "/clone_seed/seed_version", "invalid")]
    [InlineData("fraction-version", "/clone_seed/seed_version", "invalid")]
    public async Task CloneSeed_Malformed_IsRefused(string shape, string path, string reason)
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);
        JsonNode seed = shape switch
        {
            "not-object" => JsonValue.Create("template"),
            "missing-id" => new JsonObject { ["seed_version"] = 1 },
            "bad-id" => new JsonObject { ["id"] = "not-a-uuid", ["seed_version"] = 1 },
            "missing-version" => new JsonObject { ["id"] = Guid.NewGuid() },
            "zero-version" => new JsonObject { ["id"] = Guid.NewGuid(), ["seed_version"] = 0 },
            "string-version" => new JsonObject { ["id"] = Guid.NewGuid(), ["seed_version"] = "1" },
            _ => new JsonObject { ["id"] = Guid.NewGuid(), ["seed_version"] = 1.5 },
        };

        var refused = await RoleProfileCalls.CreateAsync(world, new JsonObject { ["clone_seed"] = seed });

        RoleProfileCalls.ShouldRefuse(refused, path, reason);
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var accepted = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document()));
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
    }

    /// <summary>The profile document is a closed object: every member is required and typed.</summary>
    [Theory]
    [InlineData("missing-name", "/content/name", "required")]
    [InlineData("missing-description", "/content/description", "required")]
    [InlineData("missing-language", "/content/language", "required")]
    [InlineData("missing-style", "/content/style_instructions", "required")]
    [InlineData("missing-kinds", "/content/allowed_output_kinds", "required")]
    [InlineData("number-name", "/content/name", "invalid")]
    [InlineData("null-description", "/content/description", "invalid")]
    [InlineData("null-language", "/content/language", "invalid")]
    public async Task ContentDocument_MissingOrWrongMember_IsRefused(string mutation, string path, string reason)
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);
        var document = RoleProfileCalls.Document();
        switch (mutation)
        {
            case "missing-name": document.Remove("name"); break;
            case "missing-description": document.Remove("description"); break;
            case "missing-language": document.Remove("language"); break;
            case "missing-style": document.Remove("style_instructions"); break;
            case "missing-kinds": document.Remove("allowed_output_kinds"); break;
            case "number-name": document["name"] = 5; break;
            case "null-description": document["description"] = null; break;
            default: document["language"] = null; break;
        }

        var refused = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(document));

        RoleProfileCalls.ShouldRefuse(refused, path, reason);
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);
        var accepted = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document()));
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
    }

    /// <summary>The content member's own shape and closed values are refused under their pointers.</summary>
    [Theory]
    [InlineData("text")]
    [InlineData("array")]
    [InlineData("foreign-language")]
    [InlineData("string-kinds")]
    [InlineData("empty-kinds")]
    [InlineData("unknown-kind")]
    public async Task ContentDocument_BadShapeOrValue_IsRefused(string shape)
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);
        var (body, path, reason) = BadShapeBody(shape);

        var refused = await RoleProfileCalls.CreateAsync(world, body);

        RoleProfileCalls.ShouldRefuse(refused, path, reason);
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);
        var accepted = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document(description: string.Empty)));
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
    }

    /// <summary>Duplicate JSON members are refused as invalid JSON before the document is read.</summary>
    [Theory]
    [InlineData("root")]
    [InlineData("content")]
    public async Task DuplicateJsonMember_IsRefusedNotEchoed(string placement)
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);
        var document = RoleProfileCalls.Document(name: "Sentinel duplicate").ToJsonString();
        var json = placement == "root"
            ? $"{{\"content\":{document},\"content\":{document}}}"
            : $"{{\"content\":{{\"name\":\"One\",\"name\":\"Two\",\"description\":\"d\",\"language\":\"en\",\"style_instructions\":\"s\",\"allowed_output_kinds\":[\"checklist\"]}}}}";

        var refused = await RoleProfileCalls.SendAsync(world.Client, world.As, HttpMethod.Post, world.Profiles, json);

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, refused.ErrorMessage);
        refused.ErrorCode.ShouldBe("request_invalid");
        refused.Body.GetRawText().ShouldNotContain("Two");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var accepted = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document()));
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
    }

    /// <summary>A lone surrogate in a string value is refused under its pointer, never a 500 and never echoed.</summary>
    [Theory]
    [InlineData("name", "/content/name")]
    [InlineData("reason", "/reason")]
    public async Task LoneSurrogateValue_IsRefused(string member, string path)
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);
        var document = RoleProfileCalls.Document().ToJsonString();
        var json = member == "reason"
            ? $"{{\"content\":{document},\"reason\":\"bad\\ud800reason\"}}"
            : document.Replace("\"Release reviewer\"", "\"Bad\\ud800name\"", StringComparison.Ordinal);
        json = member == "reason" ? json : $"{{\"content\":{json}}}";

        var refused = await RoleProfileCalls.SendAsync(world.Client, world.As, HttpMethod.Post, world.Profiles, json);

        RoleProfileCalls.ShouldRefuse(refused, path, "invalid_text");
        refused.Body.GetRawText().ShouldNotContain("Bad");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var accepted = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document()));
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
    }

    /// <summary>A NUL character in a name or the reason is refused as invalid text.</summary>
    [Theory]
    [InlineData("name", "/content/name")]
    [InlineData("reason", "/reason")]
    public async Task NulCharacter_IsRefused(string member, string path)
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var refused = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateWith(member, "bad\0text"));

        RoleProfileCalls.ShouldRefuse(refused, path, "invalid_text");
        refused.Body.GetRawText().ShouldNotContain("bad");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var accepted = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateWith(member, "Good text"));
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
    }

    /// <summary>A body that is not a JSON object is refused as invalid type.</summary>
    [Fact]
    public async Task NonObjectBody_IsRefused()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var refused = await RoleProfileCalls.SendAsync(world.Client, world.As, HttpMethod.Post, world.Profiles, "[1,2]");

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, refused.ErrorMessage);
        refused.ErrorCode.ShouldBe("request_invalid");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var accepted = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document()));
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
    }

    /// <summary>A create or save without <c>Idempotency-Key</c> is 400 on the header's pointer.</summary>
    [Fact]
    public async Task MissingIdempotencyKey_Is400_OnCreateAndSave()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var refusedCreate = await RoleProfileCalls.CreateAsync(
            world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document()), withIdempotencyKey: false);

        refusedCreate.Status.ShouldBe(HttpStatusCode.BadRequest, refusedCreate.ErrorMessage);
        refusedCreate.ErrorCode.ShouldBe("request_invalid");
        RoleProfileCalls.Details(refusedCreate).ShouldContain(("/Idempotency-Key", "required"));
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var id = await RoleProfileCalls.CreatedAsync(world);
        var beforeSave = await RoleProfileCalls.CountsAsync(_fixture, world);
        var refusedSave = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document()), RoleProfileCalls.Tag(1), withIdempotencyKey: false);

        refusedSave.Status.ShouldBe(HttpStatusCode.BadRequest, refusedSave.ErrorMessage);
        refusedSave.ErrorCode.ShouldBe("request_invalid");
        RoleProfileCalls.Details(refusedSave).ShouldContain(("/Idempotency-Key", "required"));
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, beforeSave);
    }

    /// <summary>The save body requires <c>content</c> and a boolean <c>retired</c>.</summary>
    [Fact]
    public async Task SaveBody_MissingContentOrRetired_IsRefused()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var id = await RoleProfileCalls.CreatedAsync(world);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var missingContent = await RoleProfileCalls.SaveAsync(
            world, id, new JsonObject { ["retired"] = false }, RoleProfileCalls.Tag(1));
        RoleProfileCalls.ShouldRefuse(missingContent, "/content", "required");

        var missingRetired = await RoleProfileCalls.SaveAsync(
            world, id, new JsonObject { ["content"] = RoleProfileCalls.Document() }, RoleProfileCalls.Tag(1));
        RoleProfileCalls.ShouldRefuse(missingRetired, "/retired", "required");

        var nullRetired = await RoleProfileCalls.SaveAsync(
            world, id, new JsonObject { ["content"] = RoleProfileCalls.Document(), ["retired"] = null }, RoleProfileCalls.Tag(1));
        RoleProfileCalls.ShouldRefuse(nullRetired, "/retired", "invalid");

        var stringRetired = await RoleProfileCalls.SaveAsync(
            world, id, new JsonObject { ["content"] = RoleProfileCalls.Document(), ["retired"] = "true" }, RoleProfileCalls.Tag(1));
        RoleProfileCalls.ShouldRefuse(stringRetired, "/retired", "invalid");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var accepted = await RoleProfileCalls.SaveAsync(
            world, id, new JsonObject { ["content"] = RoleProfileCalls.Document(), ["retired"] = true }, RoleProfileCalls.Tag(1));
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
        (await RoleProfileCalls.StoredAsync(_fixture, world, id, 2)).Retired.ShouldBeTrue();
    }

    /// <summary>A present <c>reason</c> must be a string; null and absent are accepted.</summary>
    [Fact]
    public async Task Reason_NullOrAbsentAccepted_NonStringRefused()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);
        var body = RoleProfileCalls.CreateBody(RoleProfileCalls.Document());
        body["reason"] = 5;

        var refused = await RoleProfileCalls.CreateAsync(world, body);

        RoleProfileCalls.ShouldRefuse(refused, "/reason", "invalid");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var withNull = RoleProfileCalls.CreateBody(RoleProfileCalls.Document());
        withNull["reason"] = null;
        var created = await RoleProfileCalls.CreateAsync(world, withNull);
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        (await RoleProfileCalls.StoredAsync(_fixture, world, created.Id(), 1)).Reason.ShouldBeNull();

        var saved = await RoleProfileCalls.SaveAsync(
            world, created.Id(), RoleProfileCalls.SaveBody(RoleProfileCalls.Document("Changed")), RoleProfileCalls.Tag(1));
        saved.Status.ShouldBe(HttpStatusCode.Created, saved.ErrorMessage);
    }

    /// <summary>A missing <c>If-Match</c> is 422 <c>required</c> before anything is read or written; <c>"1"</c> saves.</summary>
    [Fact]
    public async Task IfMatch_Missing_IsRequired()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var id = await RoleProfileCalls.CreatedAsync(world);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var refused = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document("Changed")), null);

        RoleProfileCalls.ShouldRefuse(refused, "/If-Match", "required");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var accepted = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document("Changed")), RoleProfileCalls.Tag(1));
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
    }

    /// <summary>An unparsable or non-positive <c>If-Match</c> is 422 <c>invalid</c> before anything is read or written; <c>"1"</c> saves.</summary>
    [Theory]
    [InlineData("\"0\"", "invalid")]
    [InlineData("\"abc\"", "invalid")]
    [InlineData("\"\"", "required")]
    [InlineData("\"-1\"", "invalid")]
    [InlineData("\"1.5\"", "invalid")]
    public async Task IfMatch_Invalid_Is422(string header, string reason)
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var id = await RoleProfileCalls.CreatedAsync(world);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var refused = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document("Changed")), header);

        RoleProfileCalls.ShouldRefuse(refused, "/If-Match", reason);
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var accepted = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document("Changed")), RoleProfileCalls.Tag(1));
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
    }

    private static (JsonObject Body, string Path, string Reason) BadShapeBody(string shape)
    {
        if (shape == "text")
        {
            return (new JsonObject { ["content"] = "text" }, "/content", "invalid");
        }

        if (shape == "array")
        {
            return (new JsonObject { ["content"] = new JsonArray("name") }, "/content", "invalid");
        }

        var document = RoleProfileCalls.Document();
        return shape switch
        {
            "foreign-language" => (RoleProfileCalls.CreateBody(Set(document, "language", "fr")), "/content/language", "not_allowed_value"),
            "string-kinds" => (RoleProfileCalls.CreateBody(Set(document, "allowed_output_kinds", "checklist")), "/content/allowed_output_kinds", "invalid"),
            "empty-kinds" => (RoleProfileCalls.CreateBody(Set(document, "allowed_output_kinds", new JsonArray())), "/content/allowed_output_kinds", "required"),
            _ => (RoleProfileCalls.CreateBody(Set(document, "allowed_output_kinds", new JsonArray("checklist", "report"))), "/content/allowed_output_kinds", "not_allowed_value"),
        };
    }

    private static JsonObject Set(JsonObject document, string member, JsonNode value)
    {
        document[member] = value;

        return document;
    }

    private static JsonObject WithExtra(JsonObject body, string pointer)
    {
        var segments = pointer.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var current = body;
        foreach (var segment in segments[..^1])
        {
            current = current[segment]!.AsObject();
        }

        current[segments[^1]] = "ignored text";

        return body;
    }
}
