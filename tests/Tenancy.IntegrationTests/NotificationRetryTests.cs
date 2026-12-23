using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Notifications.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// AC4: a retryable provider answer walks the task retry ladder, bounding Retry-After by one hour, and
/// dead-letters at the queue's attempt cap; a permanent refusal ends failed at once without throwing.
/// </summary>
[Trait("Category", "Docker")]
public sealed class NotificationRetryTests(PostgresTenancyFixture fixture)
{
    [Fact]
    public async Task Retryable_WalksLadderToDeadLetterAtCap_WithRetryAfterBoundedToOneHour()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database, emailEnabled: true);
        var org = await world.SeedOrganizationAsync();
        var id = await world.EnqueueAndGetIdAsync(org, SupportRequest("support:retry"));

        var calls = 0;
        world.Sender.Callback = (_, _, _) =>
        {
            calls++;
            return Task.FromResult(calls switch
            {
                1 => new EmailSendResult(EmailSendOutcome.Retryable, ErrorCode: "provider_busy", RetryAfter: TimeSpan.FromMinutes(2)),
                2 => new EmailSendResult(EmailSendOutcome.Retryable, ErrorCode: "provider_busy", RetryAfter: TimeSpan.FromMinutes(90)),
                _ => new EmailSendResult(EmailSendOutcome.Retryable, ErrorCode: "provider_busy"),
            });
        };

        var delays = new List<TimeSpan>();
        for (var attempt = 1; attempt <= TaskQueueWriter.DefaultMaxAttempts; attempt++)
        {
            var error = await Should.ThrowAsync<TaskRetryException>(() => world.RunSendAsync(org, id));
            error.Message.ShouldBe("provider_busy");
            delays.Add(error.MinimumDelay);

            var snapshot = (await world.ReadAsync(id))!;
            snapshot.Attempts.ShouldBe(attempt);
            snapshot.LastErrorCode.ShouldBe("provider_busy");
            if (attempt < TaskQueueWriter.DefaultMaxAttempts)
            {
                snapshot.State.ShouldBe("pending");
            }
            else
            {
                snapshot.State.ShouldBe("dead_letter");
                snapshot.SentAt.ShouldBeNull();
            }
        }

        delays[0].ShouldBe(TimeSpan.FromMinutes(2), "Retry-After is the backoff floor under the cap");
        delays[1].ShouldBe(TimeSpan.FromHours(1), "Retry-After is capped at one hour");
        delays[2].ShouldBe(TimeSpan.Zero);
        calls.ShouldBe(TaskQueueWriter.DefaultMaxAttempts);
        world.Sender.Sends.Select(s => s.IdempotencyKey).Distinct().Single().ShouldBe(id.ToString("D"));

        await Should.NotThrowAsync(() => world.RunSendAsync(org, id));
        calls.ShouldBe(TaskQueueWriter.DefaultMaxAttempts);
        var terminal = (await world.ReadAsync(id))!;
        terminal.State.ShouldBe("dead_letter");
        terminal.Attempts.ShouldBe(TaskQueueWriter.DefaultMaxAttempts);
    }

    [Fact]
    public async Task SenderThrowsOnEveryAttempt_LeavesSendingThenEndsDeadLetterOnTheLast()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database, emailEnabled: true);
        var org = await world.SeedOrganizationAsync();
        var id = await world.EnqueueAndGetIdAsync(org, SupportRequest("support:throws"));
        world.Sender.Callback = (_, _, _) => throw new InvalidOperationException("unclassified sender failure");

        for (var attempt = 1; attempt < TaskQueueWriter.DefaultMaxAttempts; attempt++)
        {
            await Should.ThrowAsync<InvalidOperationException>(() => world.RunSendAsync(org, id));
            (await world.ReadAsync(id))!.State.ShouldBe("sending");
        }

        var error = await Should.ThrowAsync<TaskRetryException>(() => world.RunSendAsync(org, id));

        error.Message.ShouldBe("send_error");
        var row = (await world.ReadAsync(id))!;
        row.State.ShouldBe("dead_letter");
        row.LastErrorCode.ShouldBe("send_error");
        row.Attempts.ShouldBe(TaskQueueWriter.DefaultMaxAttempts);
    }

    [Fact]
    public async Task Permanent_EndsFailedAtOnce_ReleasesLinkAndNeverCallsAgain()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        var source = new FakeNotificationLinkSource();
        await using var world = NotificationTestWorld.Start(fixture, database, emailEnabled: true, linkSource: source);
        var org = await world.SeedOrganizationAsync();
        var id = await world.EnqueueAndGetIdAsync(
            org,
            new NotificationRequest(
                "invite:permanent",
                NotificationTemplates.Invite,
                "invitee@example.test",
                "en",
                new Dictionary<string, string>
                {
                    [NotificationParameters.OrganizationName] = "Acme",
                    [NotificationParameters.ExpiresAt] = "2026-12-24T12:00:00Z",
                    [NotificationParameters.MembershipId] = Guid.CreateVersion7().ToString("D"),
                    [NotificationParameters.InviteVersion] = "1",
                }));
        world.Sender.Next = new EmailSendResult(EmailSendOutcome.Permanent, ErrorCode: "provider_rejected");

        await Should.NotThrowAsync(() => world.RunSendAsync(org, id));

        var row = (await world.ReadAsync(id))!;
        row.State.ShouldBe("failed");
        row.LastErrorCode.ShouldBe("provider_rejected");
        row.Attempts.ShouldBe(1);
        row.SentAt.ShouldBeNull();
        row.ProviderMessageId.ShouldBeNull();
        source.ResolveCalls.ShouldBe(1);
        source.ReleaseCalls.ShouldBe(1);

        await Should.NotThrowAsync(() => world.RunSendAsync(org, id));
        world.Sender.Sends.Count.ShouldBe(1);
        source.ReleaseCalls.ShouldBe(1);
    }

    private static NotificationRequest SupportRequest(string key) =>
        new(
            key,
            NotificationTemplates.SupportGrant,
            "ops@example.test",
            "en",
            new Dictionary<string, string>
            {
                [NotificationParameters.OrganizationName] = "Acme",
                [NotificationParameters.ExpiresAt] = "2026-12-24T12:00:00Z",
            });
}
