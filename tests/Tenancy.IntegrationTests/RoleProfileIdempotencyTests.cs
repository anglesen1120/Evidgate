using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Idempotency through the routes: a request replayed with the same key and body answers the stored response and
/// writes nothing more, the same key with a different body is 409 <c>idempotency_conflict</c>, and save keys are
/// scoped to the profile id so the same key writes two different profiles independently.
/// </summary>
/// <remarks>
/// The replay asserts status, tag, receipt and the unchanged identity/version/audit/idempotency counts together,
/// because a replay that reached the handler would append a version.
/// </remarks>
[Trait("Category", "Docker")]
public sealed class RoleProfileIdempotencyTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public RoleProfileIdempotencyTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    {
        _fixture = fixture;
        _hosts = hosts;
    }

    /// <summary>A create replayed with its key and body returns the original 201 receipt and writes nothing.</summary>
    [Fact]
    public async Task Create_ReplayedKey_ReplaysStoredResponse()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var key = RegistryApi.NewKey();
        var body = RoleProfileCalls.CreateBody(RoleProfileCalls.Document(), "First capture");

        var first = await RoleProfileCalls.CreateAsync(world, body, key);
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var replay = await RoleProfileCalls.CreateAsync(world, body, key);

        replay.Status.ShouldBe(first.Status, "a replay answers the stored response");
        replay.ETag.ShouldBe(first.ETag);
        AssertSameReceipt(replay, first);
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);
        (await RoleProfileCalls.IdentityCountAsync(_fixture, world)).ShouldBe(1);
        (await RoleProfileCalls.VersionCountAsync(_fixture, world)).ShouldBe(1);
    }

    /// <summary>A changed save replayed with its key and body returns the original 201 receipt and appends nothing.</summary>
    [Fact]
    public async Task Save_ReplayedKey_ReplaysStoredResponse()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var id = await RoleProfileCalls.CreatedAsync(world);
        var key = RegistryApi.NewKey();
        var body = RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "Idempotent save"), reason: "First change");

        var first = await RoleProfileCalls.SaveAsync(world, id, body, RoleProfileCalls.Tag(1), key);
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var replay = await RoleProfileCalls.SaveAsync(world, id, body, RoleProfileCalls.Tag(1), key);

        replay.Status.ShouldBe(first.Status, "a replay answers the stored response");
        replay.ETag.ShouldBe(first.ETag);
        AssertSameReceipt(replay, first);
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);
        (await RoleProfileCalls.VersionCountAsync(_fixture, world)).ShouldBe(2);
    }

    /// <summary>The same create key with a different body is 409 <c>idempotency_conflict</c>, and the original key still replays.</summary>
    [Fact]
    public async Task Create_SameKeyDifferentBody_Is409()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var key = RegistryApi.NewKey();
        var body = RoleProfileCalls.CreateBody(RoleProfileCalls.Document(), "Original");
        var first = await RoleProfileCalls.CreateAsync(world, body, key);
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);
        var other = RoleProfileCalls.CreateBody(RoleProfileCalls.Document(name: "Other profile"), "Original");

        var conflict = await RoleProfileCalls.CreateAsync(world, other, key);

        conflict.Status.ShouldBe(HttpStatusCode.Conflict, conflict.ErrorMessage);
        conflict.ErrorCode.ShouldBe("idempotency_conflict");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var replay = await RoleProfileCalls.CreateAsync(world, body, key);
        replay.Status.ShouldBe(HttpStatusCode.Created, "the original key still replays its stored response");
        AssertSameReceipt(replay, first);
    }

    /// <summary>The same save key with a different body is 409 <c>idempotency_conflict</c>, with nothing appended.</summary>
    [Fact]
    public async Task Save_SameKeyDifferentBody_Is409()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var id = await RoleProfileCalls.CreatedAsync(world);
        var key = RegistryApi.NewKey();
        var body = RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "First save"), reason: "First change");
        var first = await RoleProfileCalls.SaveAsync(world, id, body, RoleProfileCalls.Tag(1), key);
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);
        var other = RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "Different save"), reason: "First change");

        var conflict = await RoleProfileCalls.SaveAsync(world, id, other, RoleProfileCalls.Tag(1), key);

        conflict.Status.ShouldBe(HttpStatusCode.Conflict, conflict.ErrorMessage);
        conflict.ErrorCode.ShouldBe("idempotency_conflict");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var replay = await RoleProfileCalls.SaveAsync(world, id, body, RoleProfileCalls.Tag(1), key);
        replay.Status.ShouldBe(HttpStatusCode.Created, "the original key still replays its stored response");
        AssertSameReceipt(replay, first);
    }

    /// <summary>A changed body that differs only by its reason still conflicts on the same key.</summary>
    [Fact]
    public async Task Save_SameKeyDifferentReason_Is409()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var id = await RoleProfileCalls.CreatedAsync(world);
        var key = RegistryApi.NewKey();
        var document = RoleProfileCalls.Document(name: "Reason differs");
        var first = await RoleProfileCalls.SaveAsync(world, id, RoleProfileCalls.SaveBody(document, reason: "One"), RoleProfileCalls.Tag(1), key);
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var conflict = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(document, reason: "Two"), RoleProfileCalls.Tag(1), key);

        conflict.Status.ShouldBe(HttpStatusCode.Conflict, conflict.ErrorMessage);
        conflict.ErrorCode.ShouldBe("idempotency_conflict");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);
    }

    /// <summary>A save key is scoped to the profile id: the same key and body write two profiles independently.</summary>
    [Fact]
    public async Task Save_SameKeyOnTwoProfiles_WritesBoth()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var firstId = await RoleProfileCalls.CreatedAsync(world);
        var secondId = await RoleProfileCalls.CreatedAsync(world);
        var key = RegistryApi.NewKey();
        var body = RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "Shared key save"));

        var first = await RoleProfileCalls.SaveAsync(world, firstId, body, RoleProfileCalls.Tag(1), key);
        var second = await RoleProfileCalls.SaveAsync(world, secondId, body, RoleProfileCalls.Tag(1), key);

        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        second.Status.ShouldBe(HttpStatusCode.Created, "the key scope includes the profile id");
        first.Id().ShouldBe(firstId);
        second.Id().ShouldBe(secondId);
        first.ETag.ShouldBe("\"2\"");
        second.ETag.ShouldBe("\"2\"");
        (await RoleProfileCalls.VersionCountAsync(_fixture, world, firstId)).ShouldBe(2);
        (await RoleProfileCalls.VersionCountAsync(_fixture, world, secondId)).ShouldBe(2);

        var replay = await RoleProfileCalls.SaveAsync(world, firstId, body, RoleProfileCalls.Tag(1), key);
        replay.Status.ShouldBe(HttpStatusCode.Created, "the first profile still replays its own stored response");
        replay.Id().ShouldBe(firstId);
        (await RoleProfileCalls.VersionCountAsync(_fixture, world, firstId)).ShouldBe(2);
    }

    /// <summary>Asserts a replay returned the stored receipt: same status, tag, id, version and hash.</summary>
    private static void AssertSameReceipt(ApiAnswer actual, ApiAnswer expected)
    {
        actual.Status.ShouldBe(expected.Status, "a replay answers the stored status");
        actual.ETag.ShouldBe(expected.ETag, "a replay answers the stored tag");
        actual.Id().ShouldBe(expected.Id(), "a replay answers the stored receipt id");
        actual.Body.GetProperty("version_no").GetInt32().ShouldBe(
            expected.Body.GetProperty("version_no").GetInt32(), "a replay answers the stored version");
        actual.Text("content_hash").ShouldBe(expected.Text("content_hash"), "a replay answers the stored hash");
    }
}
