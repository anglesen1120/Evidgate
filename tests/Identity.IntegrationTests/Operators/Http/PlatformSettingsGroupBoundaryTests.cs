using System.Net;
using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Group-scoped reads and the group-bound pointer: one group never sees or names another's revision.</summary>
[Trait("Category", "Docker")]
public sealed class PlatformSettingsGroupBoundaryTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task Groups_read_and_publish_independently_and_a_pointer_cannot_name_another_groups_revision()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost(new SettingsHostConfig { OtherGroup = true });
        var actor = await world.SignInOperatorAsync(host);
        var defaultBaseline = await SettingsApi.ViewAsync(actor);
        defaultBaseline.Status.ShouldBe(HttpStatusCode.OK);
        var otherBaseline = await SettingsApi.ViewAsync(actor, PlatformSettingsGroups.Other);
        otherBaseline.Status.ShouldBe(HttpStatusCode.OK);

        var defaultPublished = await SettingsApi.PublishAsync(
            actor, defaultBaseline.ETag, SettingsApi.PublishJson(31, "mode-one"));
        defaultPublished.Status.ShouldBe(HttpStatusCode.OK);
        var otherPublished = await SettingsApi.PublishAsync(
            actor, otherBaseline.ETag, SettingsApi.PublishJson(32, "mode-two"), PlatformSettingsGroups.Other);
        otherPublished.Status.ShouldBe(HttpStatusCode.OK);

        var defaultView = await SettingsApi.ViewAsync(actor);
        defaultView.Fields.GetProperty("mode").GetString().ShouldBe("mode-one");
        var otherView = await SettingsApi.ViewAsync(actor, PlatformSettingsGroups.Other);
        otherView.Fields.GetProperty("mode").GetString().ShouldBe("mode-two");

        var defaultHistory = await SettingsApi.HistoryAsync(actor, limit: 50);
        defaultHistory.Json.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("id").GetGuid())
            .ShouldBe([defaultPublished.RevisionId, defaultBaseline.RevisionId]);
        var otherHistory = await SettingsApi.HistoryAsync(actor, PlatformSettingsGroups.Other, limit: 50);
        otherHistory.Json.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("id").GetGuid())
            .ShouldBe([otherPublished.RevisionId, otherBaseline.RevisionId]);

        var crossGroup = await Should.ThrowAsync<PostgresException>(() => host.ExecuteSuperuserSqlAsync(
            "update public.platform_setting_current set revision_id = @revision where group_name = @group",
            ("revision", otherPublished.RevisionId), ("group", PlatformSettingsGroups.Default)));
        crossGroup.SqlState.ShouldBe("23503");

        await host.ExecuteSuperuserSqlAsync(
            "update public.platform_setting_current set revision_id = @revision where group_name = @group",
            ("revision", defaultPublished.RevisionId), ("group", PlatformSettingsGroups.Default));
        (await SettingsDb.CurrentRevisionAsync(world.Database)).ShouldBe(defaultPublished.RevisionId);
    }
}
