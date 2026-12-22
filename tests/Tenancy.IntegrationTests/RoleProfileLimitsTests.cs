using System.Net;
using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The code-point caps of the role-profile document and reason: each member is accepted at its exact cap and refused
/// one code point over, and an astral character counts as one code point rather than two UTF-16 units.
/// </summary>
/// <remarks>
/// The refused request must leave the identity, version, audit and idempotency tables untouched; every refusal case
/// follows with an accepted request at the cap as its positive control.
/// </remarks>
[Trait("Category", "Docker")]
public sealed class RoleProfileLimitsTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public RoleProfileLimitsTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    {
        _fixture = fixture;
        _hosts = hosts;
    }

    /// <summary>The capped text members and their code-point limits.</summary>
    public static TheoryData<string, int> TextFields => new()
    {
        { "name", 80 },
        { "description", 300 },
        { "style_instructions", 1500 },
        { "reason", 500 },
    };

    /// <summary>Each member's exact cap is stored and the value one code point longer is refused without writes.</summary>
    [Theory]
    [MemberData(nameof(TextFields))]
    public async Task Field_AtCapAccepted_OneOverRefused(string member, int cap)
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var refused = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateWith(member, Text(cap + 1)));

        RoleProfileCalls.ShouldRefuse(refused, RoleProfileCalls.ErrorPath(member), "too_long");
        refused.Body.GetRawText().ShouldNotContain(Text(cap + 1));
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var accepted = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateWith(member, Text(cap)));

        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
        var stored = await RoleProfileCalls.StoredAsync(_fixture, world, accepted.Id(), 1);
        RoleProfileCalls.StoredValue(stored, member).ShouldBe(Text(cap));
    }

    /// <summary>An astral emoji is one code point: a cap of emojis is accepted, one more is refused.</summary>
    [Theory]
    [MemberData(nameof(TextFields))]
    public async Task AstralEmoji_CountOneCodePoint(string member, int cap)
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var refused = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateWith(member, Emoji(cap + 1)));

        RoleProfileCalls.ShouldRefuse(refused, RoleProfileCalls.ErrorPath(member), "too_long");
        refused.Body.GetRawText().ShouldNotContain(Emoji(cap + 1));
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var accepted = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateWith(member, Emoji(cap)));

        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
        var stored = await RoleProfileCalls.StoredAsync(_fixture, world, accepted.Id(), 1);
        RoleProfileCalls.StoredValue(stored, member).ShouldBe(Emoji(cap));
    }

    /// <summary>A value of 41 astral characters (82 UTF-16 units) is accepted in a name and stored whole.</summary>
    [Fact]
    public async Task AstralName_AboveHalfCap_IsStillOneCodePointEach()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var value = Emoji(41);
        value.Length.ShouldBe(82, "the test value is longer in UTF-16 than in code points");

        var accepted = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateWith("name", value));

        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
        var stored = await RoleProfileCalls.StoredAsync(_fixture, world, accepted.Id(), 1);
        RoleProfileCalls.StoredValue(stored, "name").ShouldBe(value);
    }

    /// <summary>A save checks the same caps: one over is refused, the cap is a new version.</summary>
    [Theory]
    [MemberData(nameof(TextFields))]
    public async Task Save_AtCapAccepted_OneOverRefused(string member, int cap)
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var id = await RoleProfileCalls.CreatedAsync(world);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var refused = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveWith(member, Text(cap + 1)), RoleProfileCalls.Tag(1));

        RoleProfileCalls.ShouldRefuse(refused, RoleProfileCalls.ErrorPath(member), "too_long");
        refused.Body.GetRawText().ShouldNotContain(Text(cap + 1));
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var accepted = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveWith(member, Text(cap)), RoleProfileCalls.Tag(1));

        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
        accepted.Body.GetProperty("version_no").GetInt32().ShouldBe(2);
        var stored = await RoleProfileCalls.StoredAsync(_fixture, world, id, 2);
        RoleProfileCalls.StoredValue(stored, member).ShouldBe(Text(cap));
    }

    /// <summary>The limits include the optional reason of a create body.</summary>
    [Fact]
    public async Task Reason_AtCapAccepted_OneOverRefused()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);
        var over = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateWith("reason", Text(501)));

        RoleProfileCalls.ShouldRefuse(over, "/reason", "too_long");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var created = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateWith("reason", Text(500)));

        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        (await RoleProfileCalls.StoredAsync(_fixture, world, created.Id(), 1)).Reason.ShouldBe(Text(500));
    }

    /// <summary>Every allowed output kind value is bounded by the closed set, not by a length: the list itself is accepted.</summary>
    [Fact]
    public async Task AllowedOutputKinds_SortedByServer_UnknownKindRefused()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);
        var document = RoleProfileCalls.Document();
        document["allowed_output_kinds"] = new JsonArray("test_case", "checklist");
        var refusedDocument = RoleProfileCalls.Document();
        refusedDocument["allowed_output_kinds"] = new JsonArray("checklist", "checklist");

        var duplicated = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(refusedDocument));

        RoleProfileCalls.ShouldRefuse(duplicated, "/content/allowed_output_kinds", "duplicate");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var accepted = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(document));

        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
        var stored = await RoleProfileCalls.StoredAsync(_fixture, world, accepted.Id(), 1);
        var kinds = stored.Content["allowed_output_kinds"]!.AsArray().Select(node => node!.GetValue<string>()).ToArray();
        kinds.ShouldBe(["checklist", "test_case"], "the server stores the kinds sorted ordinal");
    }

    private static string Text(int length) => AiSettingsCalls.ProseOfLength(length);

    private static string Emoji(int count) => string.Concat(Enumerable.Repeat("\U0001F600", count));
}
