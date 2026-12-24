using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Identity.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Read helpers for the recipient list, notifications and outbox rows of the support grant mail tests.</summary>
public sealed partial class SupportGrantMailTests
{
    private static async Task<TenantAdminMailList> ListRecipientsAsync(World world, Guid org)
    {
        await using var services = world.Api.Services.CreateAsyncScope();
        var provider = services.ServiceProvider;
        var factory = provider.GetRequiredService<ITenantScopeFactory>();
        await using var scope = await factory.BeginAsync(
            org, null, true, TestContext.Current.CancellationToken);
        return await provider.GetRequiredService<ITenantAdminMailRecipients>()
            .ListAsync(TestContext.Current.CancellationToken);
    }

    private async Task<List<NotificationRow>> NotificationsAsync(Guid org)
    {
        await using var connection = new NpgsqlConnection(_fixture.OwnerConnectionString(_database!));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            select notification_key, recipient_email, locale, template, params::text
              from public.notification
             where org_id = @org
             order by notification_key
            """;
        command.Parameters.AddWithValue("org", org);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<NotificationRow>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            var email = await reader.IsDBNullAsync(1, TestContext.Current.CancellationToken) ? string.Empty : reader.GetString(1);
            rows.Add(new NotificationRow(
                reader.GetString(0), email, reader.GetString(2), reader.GetString(3), reader.GetString(4)));
        }

        return rows;
    }

    private Task<long> NotificationCountAsync(Guid org) =>
        _fixture.ScalarAsync<long>(
            _database!, $"select count(*) from public.notification where org_id = '{org}'");

    private Task<long> OutboxCountAsync(Guid org, Guid grant, string? kind)
    {
        var kindFilter = kind is null ? string.Empty : $" and payload->>'kind' = '{kind}'";
        return _fixture.ScalarAsync<long>(
            _database!,
            $"""
             select count(*) from public.outbox
              where org_id = '{org}' and aggregate_type = 'support_grant' and aggregate_id = '{grant}'
                and task_type = 'identity.support_grant.notify'{kindFilter}
             """);
    }

    private Task<T> ColumnAsync<T>(string column, Guid grant) =>
        _fixture.ScalarAsync<T>(_database!, $"select {column} from public.support_grant where id = '{grant}'");
}
