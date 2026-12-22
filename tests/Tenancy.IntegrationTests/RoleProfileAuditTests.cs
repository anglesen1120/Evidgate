using System.Net;
using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The audit trail of role-profile changes: one <c>authoring.role_profile.create</c> row per created profile and one
/// <c>authoring.role_profile.update</c> row per real save, with the before/after hashes and no profile text or reason
/// anywhere; a no-op save, stale tag, refused request or replayed key writes no audit row.
/// </summary>
/// <remarks>
/// The rows are read from <c>public.audit_log</c> as stored, and the "no text" check scans every audit row of the org
/// as JSON text for unique sentinel words placed in every text member and the reason.
/// </remarks>
[Trait("Category", "Docker")]
public sealed class RoleProfileAuditTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public RoleProfileAuditTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    {
        _fixture = fixture;
        _hosts = hosts;
    }

    /// <summary>A create writes one create row naming the profile, caller and digest, and carries no text.</summary>
    [Fact]
    public async Task Create_WritesOneRow_HashesOnly()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var document = RoleProfileCalls.Document(
            name: "ZetaCreateName",
            description: "ZetaCreateDescription",
            instructions: "ZetaCreateInstructions");
        var expectedHash = RoleProfileCalls.HashOf(document);

        var created = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(document, "ZetaCreateReason"));

        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        (await RoleProfileCalls.AuditCountAsync(_fixture, world, RoleProfileCalls.AuditCreate)).ShouldBe(1, "one create, one row");
        (await RoleProfileCalls.AuditCountAsync(_fixture, world, RoleProfileCalls.AuditUpdate)).ShouldBe(0);
        var row = await RoleProfileCalls.LatestAuditAsync(_fixture, world, RoleProfileCalls.AuditCreate);

        row.ObjectType.ShouldBe("role_profile");
        row.ObjectId.ShouldBe(created.Id().ToString("D"), "the row names the profile identity");
        row.ActorType.ShouldBe("user");
        row.ActorId.ShouldBe(world.User.ToString("D"));
        row.BeforeHash.ShouldBeNull("version 1 has no before");
        row.AfterHash.ShouldBe(expectedHash["sha256:".Length..], "the audit column holds the digest bytes");
        row.Metadata.ShouldContain("1", Case.Insensitive);
        var auditText = await RoleProfileCalls.AuditTextAsync(_fixture, world);
        auditText.ShouldNotContain("ZetaCreateName", Case.Sensitive);
        auditText.ShouldNotContain("ZetaCreateDescription", Case.Sensitive);
        auditText.ShouldNotContain("ZetaCreateInstructions", Case.Sensitive);
        auditText.ShouldNotContain("ZetaCreateReason", Case.Sensitive);
    }

    /// <summary>A changed save writes one update row with both hashes and no profile text or reason.</summary>
    [Fact]
    public async Task Update_WritesOneRow_BeforeAndAfterHashes()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var first = RoleProfileCalls.Document(name: "ZetaFirst");
        var id = await RoleProfileCalls.CreatedAsync(world, first);
        var second = RoleProfileCalls.Document(
            name: "ZetaUpdateName",
            description: "ZetaUpdateDescription",
            instructions: "ZetaUpdateInstructions");

        var saved = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(second, reason: "ZetaUpdateReason"), RoleProfileCalls.Tag(1));

        saved.Status.ShouldBe(HttpStatusCode.Created, saved.ErrorMessage);
        (await RoleProfileCalls.AuditCountAsync(_fixture, world, RoleProfileCalls.AuditUpdate)).ShouldBe(1, "one change, one update row");
        (await RoleProfileCalls.AuditCountAsync(_fixture, world, RoleProfileCalls.AuditCreate)).ShouldBe(1);
        var row = await RoleProfileCalls.LatestAuditAsync(_fixture, world, RoleProfileCalls.AuditUpdate);

        row.ObjectType.ShouldBe("role_profile");
        row.ObjectId.ShouldBe(id.ToString("D"));
        row.ActorType.ShouldBe("user");
        row.ActorId.ShouldBe(world.User.ToString("D"));
        row.BeforeHash.ShouldBe(RoleProfileCalls.HashOf(first)["sha256:".Length..]);
        row.AfterHash.ShouldBe(RoleProfileCalls.HashOf(second)["sha256:".Length..]);
        row.Metadata.ShouldContain("2", Case.Insensitive);
        var auditText = await RoleProfileCalls.AuditTextAsync(_fixture, world);
        auditText.ShouldNotContain("ZetaFirst", Case.Sensitive);
        auditText.ShouldNotContain("ZetaUpdateName", Case.Sensitive);
        auditText.ShouldNotContain("ZetaUpdateDescription", Case.Sensitive);
        auditText.ShouldNotContain("ZetaUpdateInstructions", Case.Sensitive);
        auditText.ShouldNotContain("ZetaUpdateReason", Case.Sensitive);
    }

    /// <summary>Retiring is a real change and writes one update row; repeating it is a no-op and writes none.</summary>
    [Fact]
    public async Task Retire_WritesOneUpdateRow_RepeatWritesNone()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var document = RoleProfileCalls.Document(name: "ZetaRetireName");
        var id = await RoleProfileCalls.CreatedAsync(world, document);

        var retired = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(document, retired: true, reason: "ZetaRetireReason"), RoleProfileCalls.Tag(1));

        retired.Status.ShouldBe(HttpStatusCode.Created, retired.ErrorMessage);
        (await RoleProfileCalls.AuditCountAsync(_fixture, world, RoleProfileCalls.AuditUpdate)).ShouldBe(1);
        (await RoleProfileCalls.AuditTextAsync(_fixture, world)).ShouldNotContain("ZetaRetireReason", Case.Sensitive);

        var repeat = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(document, retired: true), RoleProfileCalls.Tag(2));

        repeat.Status.ShouldBe(HttpStatusCode.OK, repeat.ErrorMessage);
        (await RoleProfileCalls.AuditCountAsync(_fixture, world, RoleProfileCalls.AuditUpdate)).ShouldBe(1, "a repeated retired save is a no-op");
        (await RoleProfileCalls.AuditCountAsync(_fixture, world)).ShouldBe(2, "one create row and one update row");
    }

    /// <summary>A no-op, stale, refused or replayed request appends no audit row; a real save after them appends one.</summary>
    [Fact]
    public async Task NoOpStaleRefusedAndReplay_WriteNoNewAuditRows()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var createKey = RegistryApi.NewKey();
        var document = RoleProfileCalls.Document(name: "ZetaControlName");
        var created = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(document, "ZetaControlReason"), createKey);
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var id = created.Id();
        (await RoleProfileCalls.AuditCountAsync(_fixture, world)).ShouldBe(1);

        var replayCreate = await RoleProfileCalls.CreateAsync(
            world, RoleProfileCalls.CreateBody(document, "ZetaControlReason"), createKey);
        replayCreate.Status.ShouldBe(HttpStatusCode.Created);
        (await RoleProfileCalls.AuditCountAsync(_fixture, world)).ShouldBe(1, "a replayed create wrote nothing");

        var noop = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(document, reason: "Ignored reason"), RoleProfileCalls.Tag(1));
        noop.Status.ShouldBe(HttpStatusCode.OK, noop.ErrorMessage);
        (await RoleProfileCalls.AuditCountAsync(_fixture, world)).ShouldBe(1, "a no-op is not audited");

        var stale = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "Stale")), RoleProfileCalls.Tag(9));
        stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        (await RoleProfileCalls.AuditCountAsync(_fixture, world)).ShouldBe(1, "a stale save is not audited");

        var refused = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveWith("name", new string('a', 81)), RoleProfileCalls.Tag(1));
        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await RoleProfileCalls.AuditCountAsync(_fixture, world)).ShouldBe(1, "a refused save is not audited");

        var refusedCreate = await RoleProfileCalls.CreateAsync(
            world, new JsonObject { ["clone_seed"] = new JsonObject { ["id"] = Guid.NewGuid(), ["seed_version"] = 1 } });
        refusedCreate.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await RoleProfileCalls.AuditCountAsync(_fixture, world)).ShouldBe(1, "a refused create is not audited");

        var saveKey = RegistryApi.NewKey();
        var changed = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "ZetaChanged"), reason: "ZetaSavedReason"), RoleProfileCalls.Tag(1), saveKey);
        changed.Status.ShouldBe(HttpStatusCode.Created, changed.ErrorMessage);
        (await RoleProfileCalls.AuditCountAsync(_fixture, world)).ShouldBe(2, "one real change is audited once");

        var replaySave = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "ZetaChanged"), reason: "ZetaSavedReason"), RoleProfileCalls.Tag(1), saveKey);
        replaySave.Status.ShouldBe(HttpStatusCode.Created);
        (await RoleProfileCalls.AuditCountAsync(_fixture, world)).ShouldBe(2, "a replayed save wrote nothing");
        (await RoleProfileCalls.AuditTextAsync(_fixture, world)).ShouldNotContain("ZetaSavedReason", Case.Sensitive);
    }
}
