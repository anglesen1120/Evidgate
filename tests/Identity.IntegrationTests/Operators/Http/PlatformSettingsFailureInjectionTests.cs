using System.Net;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Acceptance 3: a failed validation, audit, notice or commit leaves every row unchanged.</summary>
[Trait("Category", "Docker")]
public sealed class PlatformSettingsFailureInjectionTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task Validation_failure_leaves_revision_pointer_audit_and_notice_unchanged()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost(new SettingsHostConfig
        {
            Check = (fields, _) => ValueTask.FromResult(fields.GetProperty("limit").GetInt32() != 7),
        });
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await SettingsApi.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var before = await SettingsDb.StateAsync(world.Database);

        var refused = await SettingsApi.PublishAsync(actor, baseline.ETag, SettingsApi.PublishJson(7));
        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("settings_check_failed");
        (await SettingsDb.StateAsync(world.Database)).ShouldBe(before);

        var ok = await SettingsApi.PublishAsync(actor, baseline.ETag, SettingsApi.PublishJson(31));
        ok.Status.ShouldBe(HttpStatusCode.OK);
        (await SettingsDb.StateAsync(world.Database)).Revisions.ShouldBe(2);
    }

    [Theory]
    [InlineData("audit")]
    [InlineData("notice")]
    public async Task Audit_or_notice_failure_rolls_back_revision_pointer_audit_and_notice(string fault)
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost();
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await SettingsApi.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var before = await SettingsDb.StateAsync(world.Database);

        try
        {
            if (fault == "audit")
            {
                await SettingsFaults.InjectAuditFailureAsync(host);
            }
            else
            {
                await SettingsFaults.InjectNoticeFailureAsync(host);
            }

            var failed = await SettingsApi.PublishAsync(actor, baseline.ETag, SettingsApi.PublishJson(31));
            ((int)failed.Status).ShouldBeGreaterThanOrEqualTo(500);
            (await SettingsDb.StateAsync(world.Database)).ShouldBe(before);
        }
        finally
        {
            await SettingsFaults.RemoveAsync(host);
        }

        var ok = await SettingsApi.PublishAsync(actor, baseline.ETag, SettingsApi.PublishJson(31));
        ok.Status.ShouldBe(HttpStatusCode.OK);
        (await SettingsDb.StateAsync(world.Database)).Revisions.ShouldBe(2);
    }

    [Fact]
    public async Task Commit_failure_rolls_back_revision_pointer_audit_and_notice()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost();
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await SettingsApi.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var before = await SettingsDb.StateAsync(world.Database);

        try
        {
            await SettingsFaults.InjectCommitFailureAsync(host);
            var failed = await SettingsApi.PublishAsync(actor, baseline.ETag, SettingsApi.PublishJson(31));
            ((int)failed.Status).ShouldBeGreaterThanOrEqualTo(500);
            (await SettingsDb.StateAsync(world.Database)).ShouldBe(before);
        }
        finally
        {
            await SettingsFaults.RemoveAsync(host);
        }

        var ok = await SettingsApi.PublishAsync(actor, baseline.ETag, SettingsApi.PublishJson(31));
        ok.Status.ShouldBe(HttpStatusCode.OK);
        var state = await SettingsDb.StateAsync(world.Database);
        state.Revisions.ShouldBe(2);
        state.Notices.ShouldBe(1);
        state.CurrentRevision.ShouldBe(ok.RevisionId);
    }
}
