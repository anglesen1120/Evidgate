using Npgsql;
using Shouldly;
using Xunit;
using static Persistence.IntegrationTests.PlatformSettingsTestSupport;

namespace Persistence.IntegrationTests;

/// <summary>
/// The publish definer's precondition boundary: a publish without an expected revision, or with another group's
/// revision, is not a conditional update and must leave every row unchanged.
/// </summary>
[Collection(PersistenceSuite.Name)]
[Trait("Category", "Docker")]
public sealed class PlatformSettingsPublishGuardTests
{
    private readonly PostgresPersistenceFixture _fixture;

    public PlatformSettingsPublishGuardTests(PostgresPersistenceFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Publish_WithNullExpectedRevision_IsRefused_AndChangesNothing()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));

        var group = "publish.null.expected";
        var operatorId = await AddOperatorAsync(owner);
        var hashes = new[] { await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1)) };
        (await BootstrapAsync(auth, hashes, group, Values())).ShouldBe("created");
        var baseline = await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, group);

        var answer = await PublishAsync(
            auth, hashes, group, expectedRevision: null, Guid.CreateVersion7(),
            Values("""{"max_lifetime_days":41}"""));

        answer.Outcome.ShouldBe("stale", "a publish without an expected revision is not a conditional update");
        answer.RevisionId.ShouldBe(baseline);
        (await CountAsync(owner, "public.platform_setting_revision", "group_name = 'publish.null.expected'")).ShouldBe(1);
        (await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, group)).ShouldBe(baseline);
        (await CountAsync(owner, "public.platform_setting_notice", "group_name = 'publish.null.expected'")).ShouldBe(0);
        (await CountAsync(
                owner,
                "public.platform_operator_audit",
                "setting_group = 'publish.null.expected' and action = 'platform_setting.publish'")).ShouldBe(0);
    }

    [Fact]
    public async Task Publish_WithAnotherGroupsExpectedRevision_IsStale_NotPublished()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));

        var operatorId = await AddOperatorAsync(owner);
        var hashes = new[] { await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1)) };
        (await BootstrapAsync(auth, hashes, "publish.own", Values())).ShouldBe("created");
        (await BootstrapAsync(auth, hashes, "publish.other", Values())).ShouldBe("created");
        var own = await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, "publish.own");
        var other = await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, "publish.other");
        own.ShouldNotBe(other);

        var answer = await PublishAsync(
            auth, hashes, "publish.own", other, Guid.CreateVersion7(), Values("""{"max_lifetime_days":41}"""));

        answer.Outcome.ShouldBe("stale");
        answer.RevisionId.ShouldBe(own, "the answer names this group's current revision, never another group's");
        (await CountAsync(owner, "public.platform_setting_revision", "group_name = 'publish.own'")).ShouldBe(1);
        (await PlatformSettingsSchemaTests.CurrentRevisionAsync(owner, "publish.own")).ShouldBe(own);
    }
}
