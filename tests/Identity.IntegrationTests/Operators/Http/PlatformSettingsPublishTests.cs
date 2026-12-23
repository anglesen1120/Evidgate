using System.Net;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Acceptance 2 and the publish contracts over the real operator host.</summary>
[Trait("Category", "Docker")]
public sealed class PlatformSettingsPublishTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task Two_publishes_from_one_etag_let_one_win_and_answer_the_other_412_with_the_winner_etag()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var barrier = new ArrivalBarrier(2);
        var host = world.NewHost(new SettingsHostConfig { Check = barrier.CheckAsync() });
        var first = await world.SignInOperatorAsync(host);
        var second = await world.SignInOperatorAsync(host);
        var baseline = await SettingsApi.ViewAsync(first);
        baseline.Status.ShouldBe(HttpStatusCode.OK);

        const string firstMode = "mode-winner-one";
        const string secondMode = "mode-loser-two";
        var firstTask = SettingsApi.PublishAsync(first, baseline.ETag, SettingsApi.PublishJson(41, firstMode));
        var secondTask = SettingsApi.PublishAsync(second, baseline.ETag, SettingsApi.PublishJson(42, secondMode));
        var answers = await Task.WhenAll(firstTask, secondTask);

        var winner = answers.Single(answer => answer.Status == HttpStatusCode.OK);
        var loser = answers.Single(answer => answer.Status == HttpStatusCode.PreconditionFailed);
        winner.RevisionId.ShouldNotBe(baseline.RevisionId);
        winner.ETag.ShouldBe($"\"{winner.RevisionId:D}\"");
        loser.ETag.ShouldBe(winner.ETag);
        loser.ErrorCode.ShouldBe("precondition_failed");
        loser.Body.ShouldNotContain(firstMode);
        loser.Body.ShouldNotContain(secondMode);

        var winningMode = winner.Fields.GetProperty("mode").GetString();
        (winningMode == firstMode || winningMode == secondMode).ShouldBeTrue();
        var state = await SettingsDb.StateAsync(world.Database);
        state.Revisions.ShouldBe(2);
        state.CurrentRevision.ShouldBe(winner.RevisionId);
        state.Notices.ShouldBe(1);
        (await SettingsDb.AuditCountAsync(
                world.Database, PlatformSettingsGroups.Default, "platform_setting.publish"))
            .ShouldBe(1);
        (await SettingsDb.ScalarAsync<string>(
                world.Database,
                "select new_values -> 'fields' ->> 'mode' from public.platform_setting_revision where id = @id",
                ("id", winner.RevisionId)))
            .ShouldBe(winningMode);
    }

    [Fact]
    public async Task Missing_or_wildcard_or_malformed_precondition_changes_nothing()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost();
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await SettingsApi.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var before = await SettingsDb.StateAsync(world.Database);

        var attempts = new (string? IfMatch, HttpStatusCode Status, string Code)[]
        {
            (null, HttpStatusCode.PreconditionRequired, "precondition_required"),
            ("*", HttpStatusCode.BadRequest, "request_invalid"),
            ("\"not-a-guid\"", HttpStatusCode.BadRequest, "request_invalid"),
            ("abc", HttpStatusCode.BadRequest, "request_invalid"),
        };
        foreach (var attempt in attempts)
        {
            var answer = await SettingsApi.PublishAsync(actor, attempt.IfMatch, SettingsApi.PublishJson(31));
            answer.Status.ShouldBe(attempt.Status, $"If-Match {attempt.IfMatch ?? "<absent>"}");
            answer.ErrorCode.ShouldBe(attempt.Code);
            (await SettingsDb.StateAsync(world.Database)).ShouldBe(before);
        }

        var ok = await SettingsApi.PublishAsync(actor, baseline.ETag, SettingsApi.PublishJson(31));
        ok.Status.ShouldBe(HttpStatusCode.OK);
        (await SettingsDb.StateAsync(world.Database)).Revisions.ShouldBe(2);
    }

    [Fact]
    public async Task Invalid_bodies_and_the_group_check_change_nothing()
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

        var attempts = new (string Body, HttpStatusCode Status, string Code)[]
        {
            ("{not-json", HttpStatusCode.BadRequest, "request_invalid"),
            ("[]", HttpStatusCode.BadRequest, "request_invalid"),
            ("""{"fields":{"limit":31}}""", HttpStatusCode.UnprocessableEntity, "request_invalid"),
            ("""{"fields":{"limit":31,"mode":"alpha","unknown":true}}""", HttpStatusCode.UnprocessableEntity, "request_invalid"),
            ("""{"fields":{"limit":0,"mode":"alpha"}}""", HttpStatusCode.UnprocessableEntity, "request_invalid"),
            ("""{"fields":{"limit":1001,"mode":"alpha"}}""", HttpStatusCode.UnprocessableEntity, "request_invalid"),
            ("""{"fields":{"limit":31,"mode":"Bearer abcdefghijklmnop"}}""", HttpStatusCode.UnprocessableEntity, "request_invalid"),
            ("""{"fields":{"limit":7,"mode":"alpha"}}""", HttpStatusCode.UnprocessableEntity, "settings_check_failed"),
            ("""{"fields":{"limit":31,"mode":"alpha"},"secrets":{"unknown_slot":"value"}}""", HttpStatusCode.UnprocessableEntity, "request_invalid"),
            // Escapes no text column can carry: in a value, in a slot name and in a top-level name.
            ("""{"fields":{"limit":31,"mode":"alpha"},"secrets":{"api_key":"\ud800"}}""", HttpStatusCode.BadRequest, "request_invalid"),
            ("""{"fields":{"limit":31,"mode":"alpha"},"secrets":{"\ud800":"value"}}""", HttpStatusCode.BadRequest, "request_invalid"),
            ("""{"\ud800":1}""", HttpStatusCode.BadRequest, "request_invalid"),
            ("""{"fields":{"limit":31,"mode":"alpha"},"secrets":{"unknown_slot":""}}""", HttpStatusCode.UnprocessableEntity, "request_invalid"),
        };
        foreach (var attempt in attempts)
        {
            var answer = await SettingsApi.PublishAsync(actor, baseline.ETag, attempt.Body);
            answer.Status.ShouldBe(attempt.Status, attempt.Body);
            answer.ErrorCode.ShouldBe(attempt.Code, attempt.Body);
            (await SettingsDb.StateAsync(world.Database)).ShouldBe(before);
        }

        var ok = await SettingsApi.PublishAsync(actor, baseline.ETag, SettingsApi.PublishJson(31));
        ok.Status.ShouldBe(HttpStatusCode.OK);
        (await SettingsDb.StateAsync(world.Database)).Revisions.ShouldBe(2);
    }

    [Fact]
    public async Task A_blank_secret_keeps_the_version_and_the_publish_answer_matches_the_next_read()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost();
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await SettingsApi.ViewAsync(actor);
        var secret = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [PlatformSettingsGroups.SecretSlot] = "marker-kept-secret",
        };
        var rotated = await SettingsApi.PublishAsync(actor, baseline.ETag, SettingsApi.PublishJson(30, secrets: secret));
        rotated.Status.ShouldBe(HttpStatusCode.OK);
        var readAfterRotation = await SettingsApi.ViewAsync(actor);
        // jsonb reorders object keys, so the two answers are compared as JSON values.
        System.Text.Json.JsonElement.DeepEquals(rotated.Json, readAfterRotation.Json).ShouldBeTrue(rotated.Body);
        rotated.ETag.ShouldBe(readAfterRotation.ETag);

        secret[PlatformSettingsGroups.SecretSlot] = "";
        var kept = await SettingsApi.PublishAsync(actor, rotated.ETag, SettingsApi.PublishJson(31, secrets: secret));

        kept.Status.ShouldBe(HttpStatusCode.OK);
        System.Text.Json.JsonElement.DeepEquals(kept.Json.GetProperty("secrets"), rotated.Json.GetProperty("secrets")).ShouldBeTrue(kept.Body);
        (await SettingsConsumer.ReadFreshSecretAsync(host)).ShouldBe("marker-kept-secret");
        System.Text.Json.JsonElement.DeepEquals((await SettingsApi.ViewAsync(actor)).Json, kept.Json).ShouldBeTrue(kept.Body);
    }

    [Fact]
    public async Task A_secret_rotation_needs_a_fresh_sign_in_while_a_fields_only_publish_does_not()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost();
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await SettingsApi.ViewAsync(actor);
        var firstSecret = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [PlatformSettingsGroups.SecretSlot] = "marker-first-secret",
        };
        var published = await SettingsApi.PublishAsync(actor, baseline.ETag, SettingsApi.PublishJson(30, secrets: firstSecret));
        published.Status.ShouldBe(HttpStatusCode.OK);
        (await SettingsConsumer.ReadFreshSecretAsync(host)).ShouldBe("marker-first-secret");

        await host.ExecuteSuperuserSqlAsync(
            """
            set session_replication_role = replica;
            update public.platform_operator_session s
               set created_at = now() - interval '20 minutes'
              from public.platform_operator o
             where s.operator_id = o.id and o.issuer = @issuer and o.subject = @subject and s.revoked_at is null;
            set session_replication_role = origin;
            """,
            ("issuer", OperatorHttpTestHost.Issuer), ("subject", actor.Subject));
        var before = await SettingsDb.StateAsync(world.Database);

        var rotated = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [PlatformSettingsGroups.SecretSlot] = "marker-second-secret",
        };
        var refused = await SettingsApi.PublishAsync(
            actor, published.ETag, SettingsApi.PublishJson(31, secrets: rotated));
        refused.Status.ShouldBe(HttpStatusCode.Forbidden);
        refused.ErrorCode.ShouldBe("sign_in_required");
        (await SettingsDb.StateAsync(world.Database)).ShouldBe(before);
        (await SettingsConsumer.ReadFreshSecretAsync(host)).ShouldBe("marker-first-secret");

        var fieldsOnly = await SettingsApi.PublishAsync(actor, published.ETag, SettingsApi.PublishJson(31));
        fieldsOnly.Status.ShouldBe(HttpStatusCode.OK);
        (await SettingsConsumer.ReadFreshSecretAsync(host)).ShouldBe("marker-first-secret");

        var fresh = await world.SignInOperatorAsync(host, actor.Subject);
        var accepted = await SettingsApi.PublishAsync(
            fresh, fieldsOnly.ETag, SettingsApi.PublishJson(32, secrets: rotated));
        accepted.Status.ShouldBe(HttpStatusCode.OK);
        (await SettingsConsumer.ReadFreshSecretAsync(host)).ShouldBe("marker-second-secret");
    }
}
