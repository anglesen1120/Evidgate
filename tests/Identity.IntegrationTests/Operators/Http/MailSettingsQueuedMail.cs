using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Modules.Notifications.Delivery;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>One organization's queued notifications, sent by the registered worker task on a running host.</summary>
internal sealed class QueuedMail(DatabaseFixture database, OperatorHttpTestHost host, Guid orgId)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static async Task<QueuedMail> CreateAsync(DatabaseFixture database, OperatorHttpTestHost host)
    {
        var org = Guid.CreateVersion7();
        await SettingsDb.ExecuteAsync(
            database,
            "insert into public.organization (id, name, slug) values (@id, 'Queued mail', @slug)",
            ("id", org),
            ("slug", "queued-" + org.ToString("N")[^8..]));
        return new QueuedMail(database, host, org);
    }

    internal async Task<Guid> EnqueueAsync(string recipient)
    {
        await using var services = host.Services.CreateAsyncScope();
        var factory = services.ServiceProvider.GetRequiredService<ITenantScopeFactory>();
        var requester = services.ServiceProvider.GetRequiredService<INotificationRequester>();
        await using var scope = await factory.BeginAsync(orgId, null, false, Token);
        var id = await requester.EnqueueAsync(
            new NotificationRequest(
                "queued-mail:" + Guid.CreateVersion7().ToString("N"),
                NotificationTemplates.SupportGrant,
                recipient,
                "en",
                new Dictionary<string, string>
                {
                    ["organization_name"] = "Queued mail",
                    ["expires_at"] = DateTimeOffset.UtcNow.AddDays(1).ToString("O"),
                }),
            Token);
        await scope.CommitAsync(Token);
        return id;
    }

    internal Task RunAsync(Guid notificationId)
    {
        var invoker = host.Services.GetServices<ITaskHandlerInvoker>()
            .Single(candidate => candidate.TaskType == NotificationSendHandler.TaskTypeName);
        var payload = JsonSerializer.Serialize(new Dictionary<string, object?> { ["notification_id"] = notificationId });
        return invoker.InvokeWithoutScopeAsync(payload, orgId, Token).AsTask();
    }

    internal Task<string> StateAsync(Guid notificationId) => SettingsDb.ScalarAsync<string>(
        database, "select state from public.notification where id = @id", ("id", notificationId));

    internal async Task SuppressAsync(string address)
    {
        var eventId = "evt-" + Guid.CreateVersion7().ToString("N");
        var outcome = await host.Services.GetRequiredService<EmailSuppressions>()
            .RecordAsync(address, "bounce", eventId, SHA256.HashData(Encoding.UTF8.GetBytes(eventId)), Token);
        outcome.ShouldBe("recorded");
    }
}
