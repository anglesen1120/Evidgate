using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// AC1 and the requester's closed vocabularies: the row and its outbox row commit or vanish together,
/// a repeated key makes one row, and nothing outside the allowlist reaches the stored parameters.
/// </summary>
[Trait("Category", "Docker")]
public sealed class NotificationRequesterTests(PostgresTenancyFixture fixture)
{
    private const string TokenShaped = "evgi_AbCdEf123456_";

    [Fact]
    public async Task Enqueue_Rollback_LeavesNoNotificationOrOutboxRow()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database);
        var org = await world.SeedOrganizationAsync();

        await world.EnqueueAsync(org, SupportRequest("invite:rollback"), commit: false);

        (await fixture.ScalarAsync<long>(database, $"select count(*) from public.notification where org_id = '{org}'"))
            .ShouldBe(0);
        (await fixture.ScalarAsync<long>(database, $"select count(*) from public.outbox where org_id = '{org}'"))
            .ShouldBe(0);
    }

    [Fact]
    public async Task Enqueue_SameKeyTwice_ReturnsOneRowAndOneOutboxRow()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database);
        var org = await world.SeedOrganizationAsync();

        var first = await world.EnqueueAndGetIdAsync(org, SupportRequest("support:same"));
        var second = await world.EnqueueAndGetIdAsync(org, SupportRequest("support:same"));

        second.ShouldBe(first);
        (await fixture.ScalarAsync<long>(database, $"select count(*) from public.notification where org_id = '{org}'"))
            .ShouldBe(1);
        (await fixture.ScalarAsync<long>(database, $"select count(*) from public.outbox where org_id = '{org}' and task_type = 'notification.send'"))
            .ShouldBe(1);
    }

    [Fact]
    public async Task Enqueue_TwoParallelTransactions_OneRowOneOutboxRow()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database);
        var org = await world.SeedOrganizationAsync();
        var request = SupportRequest("support:parallel");
        var firstInserted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = Task.Run(async () =>
        {
            await using var services = world.Provider.CreateAsyncScope();
            var scopes = services.ServiceProvider.GetRequiredService<ITenantScopeFactory>();
            var requester = services.ServiceProvider.GetRequiredService<INotificationRequester>();
            var token = TestContext.Current.CancellationToken;
            await using var scope = await scopes.BeginAsync(org, null, false, token);
            var id = await requester.EnqueueAsync(request, token);
            firstInserted.TrySetResult();
            await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
            await Task.Delay(200, token).ConfigureAwait(false);
            await scope.CommitAsync(token).ConfigureAwait(false);
            return id;
        });

        var second = Task.Run(async () =>
        {
            await firstInserted.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken).ConfigureAwait(false);
            await using var services = world.Provider.CreateAsyncScope();
            var scopes = services.ServiceProvider.GetRequiredService<ITenantScopeFactory>();
            var requester = services.ServiceProvider.GetRequiredService<INotificationRequester>();
            var token = TestContext.Current.CancellationToken;
            await using var scope = await scopes.BeginAsync(org, null, false, token);
            secondStarted.TrySetResult();
            var id = await requester.EnqueueAsync(request, token);
            await scope.CommitAsync(token).ConfigureAwait(false);
            return id;
        });

        var ids = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        ids[0].ShouldBe(ids[1]);
        (await fixture.ScalarAsync<long>(database, $"select count(*) from public.notification where org_id = '{org}'"))
            .ShouldBe(1);
        (await fixture.ScalarAsync<long>(database, $"select count(*) from public.outbox where org_id = '{org}' and task_type = 'notification.send'"))
            .ShouldBe(1);
    }

    [Fact]
    public async Task Enqueue_InviteStoresSealedShapeWithoutTokenOrLinkAndAppliesExpiryDefault()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database);
        var org = await world.SeedOrganizationAsync();
        var membership = Guid.CreateVersion7();
        var request = new NotificationRequest(
            "invite:one",
            NotificationTemplates.Invite,
            "invitee@example.test",
            "vi",
            new Dictionary<string, string>
            {
                [NotificationParameters.OrganizationName] = " Acme\r\nCorp ",
                [NotificationParameters.ExpiresAt] = "2026-12-24T12:00:00Z",
                [NotificationParameters.MembershipId] = membership.ToString("D"),
                [NotificationParameters.InviteVersion] = "3",
            });

        var id = await world.EnqueueAndGetIdAsync(org, request);

        var snapshot = await world.ReadAsync(id);
        snapshot.ShouldNotBeNull();
        var row = snapshot!;
        row.State.ShouldBe("pending");
        row.Locale.ShouldBe("vi");
        row.ExpiresAt.ShouldBe(world.Clock.GetUtcNow().AddHours(24));
        row.ParamsJson.ShouldNotContain(TokenShaped);
        row.ParamsJson.ShouldNotContain("evgi_");
        row.ParamsJson.ShouldNotContain("http");
        row.ParamsJson.ShouldContain("Acme");
        row.ParamsJson.ShouldNotContain("\\r");
        row.ParamsJson.ShouldNotContain("\\n");
    }

    [Fact]
    public async Task Enqueue_CleansAndTruncatesOrganizationName()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database);
        var org = await world.SeedOrganizationAsync();
        var longName = "Acme\u0007\u0001" + new string('z', 250);
        var request = SupportRequest("support:clean") with
        {
            Parameters = new Dictionary<string, string>
            {
                [NotificationParameters.OrganizationName] = longName,
                [NotificationParameters.ExpiresAt] = "2026-12-24T12:00:00Z",
            },
        };

        var id = await world.EnqueueAndGetIdAsync(org, request);
        var row = (await world.ReadAsync(id))!;
        row.Locale.ShouldBe("en");
        using var document = JsonDocument.Parse(row.ParamsJson);
        var name = document.RootElement.GetProperty("organization_name").GetString()!;

        name.Length.ShouldBe(200);
        name.ShouldStartWith("Acm");
        name.ShouldNotContain("\u0007");
    }

    [Fact]
    public async Task Enqueue_RefusesMalformedRequest()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database);
        var org = await world.SeedOrganizationAsync();
        var cases = new (string Template, string Recipient)[]
        {
            (NotificationTemplates.SupportGrant, "line\r\nbreak"),
            (NotificationTemplates.SupportGrant, " with space"),
            (NotificationTemplates.SupportGrant, "a<b>@example.test"),
            (NotificationTemplates.SupportGrant, "a@example.test,b@example.test"),
            (NotificationTemplates.SupportGrant, "Name <a@example.test>"),
            ("unknown_template", "a@example.test"),
        };

        foreach (var (template, recipient) in cases)
        {
            var request = SupportRequest("key", recipient) with { Template = template };
            var error = await Should.ThrowAsync<ArgumentException>(() => world.EnqueueAsync(org, request));
            error.Message.ShouldNotContain(recipient);
        }

        (await fixture.ScalarAsync<long>(database, $"select count(*) from public.notification where org_id = '{org}'"))
            .ShouldBe(0);
    }

    [Fact]
    public async Task Enqueue_RefusesUnknownParameterOrTokenValue_WithoutStoredRows()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database);
        var org = await world.SeedOrganizationAsync();
        var unknownKey = SupportRequest("support:badkey") with
        {
            Parameters = new Dictionary<string, string>
            {
                [NotificationParameters.OrganizationName] = "Acme",
                ["link"] = "https://example.test/invite",
            },
        };
        var tokenValue = SupportRequest("support:badtoken") with
        {
            Parameters = new Dictionary<string, string>
            {
                [NotificationParameters.OrganizationName] = TokenShaped,
                [NotificationParameters.ExpiresAt] = "2026-12-24T12:00:00Z",
            },
        };

        await Should.ThrowAsync<ArgumentException>(() => world.EnqueueAsync(org, unknownKey));
        await Should.ThrowAsync<ArgumentException>(() => world.EnqueueAsync(org, tokenValue));

        (await fixture.ScalarAsync<long>(database, $"select count(*) from public.notification where org_id = '{org}'"))
            .ShouldBe(0);
        (await fixture.ScalarAsync<long>(database, $"select count(*) from public.outbox where org_id = '{org}'"))
            .ShouldBe(0);
    }

    [Fact]
    public async Task Enqueue_RefusesMissingPrintedValue_AndAcceptsAnAmpersandAddress()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database);
        var org = await world.SeedOrganizationAsync();
        var missing = SupportRequest("support:missing") with
        {
            Parameters = new Dictionary<string, string> { [NotificationParameters.OrganizationName] = "Acme" },
        };
        var blank = SupportRequest("support:blank") with
        {
            Parameters = new Dictionary<string, string>
            {
                [NotificationParameters.OrganizationName] = " \r\n ",
                [NotificationParameters.ExpiresAt] = "2026-12-24T12:00:00Z",
            },
        };

        await Should.ThrowAsync<ArgumentException>(() => world.EnqueueAsync(org, missing));
        await Should.ThrowAsync<ArgumentException>(() => world.EnqueueAsync(org, blank));
        (await fixture.ScalarAsync<long>(database, $"select count(*) from public.notification where org_id = '{org}'"))
            .ShouldBe(0);

        var id = await world.EnqueueAndGetIdAsync(org, SupportRequest("support:ampersand", "r&d@example.test"));

        (await world.ReadAsync(id))!.RecipientEmail.ShouldBe("r&d@example.test");
    }

    [Fact]
    public async Task Enqueue_KeyReusedForAnotherRecipient_IsRefusedAndKeepsTheFirstMail()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        await using var world = NotificationTestWorld.Start(fixture, dedicated.Name);
        var org = await world.SeedOrganizationAsync();
        await world.EnqueueAsync(org, SupportRequest("support:reused"));

        var error = await Should.ThrowAsync<InvalidOperationException>(
            () => world.EnqueueAsync(org, SupportRequest("support:reused") with { Recipient = "other@example.test" }));

        error.Message.ShouldNotContain("@");
        (await fixture.ScalarAsync<long>(dedicated.Name, "select count(*) from public.notification"))
            .ShouldBe(1);
    }

    [Fact]
    public async Task Enqueue_AddressWithLongParts_IsAccepted()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        await using var world = NotificationTestWorld.Start(fixture, dedicated.Name);
        var org = await world.SeedOrganizationAsync();
        var address = $"{new string('l', 70)}@{new string('d', 70)}.example.test";

        var id = await world.EnqueueAndGetIdAsync(org, SupportRequest("support:long") with { Recipient = address });

        (await world.ReadAsync(id))!.RecipientEmail.ShouldBe(address);
    }

    private static NotificationRequest SupportRequest(
        string key,
        string recipient = "ops@example.test",
        DateTimeOffset? usefulUntil = null) =>
        new(
            key,
            NotificationTemplates.SupportGrant,
            recipient,
            "fr",
            new Dictionary<string, string>
            {
                [NotificationParameters.OrganizationName] = "Acme",
                [NotificationParameters.ExpiresAt] = "2026-12-24T12:00:00Z",
            },
            usefulUntil);
}
