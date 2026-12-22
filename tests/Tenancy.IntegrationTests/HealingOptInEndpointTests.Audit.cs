using System.Text.Json;
using Shouldly;

namespace Tenancy.IntegrationTests;

public sealed partial class HealingOptInEndpointTests
{
    private async Task<long> AuditCountAsync(World world, string action) =>
        await _fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.audit_log where org_id = '{world.Org:D}' and action = '{action}'");

    private async Task<AuditEntry> LatestAuditAsync(World world, string action)
    {
        var row = await _fixture.ScalarAsync<string>(
            world.Database,
            $$"""
            select actor_type || '|' || actor_id || '|' || coalesce(object_type, '-') || '|'
                   || coalesce(object_id, '-') || '|' || coalesce(metadata::text, '{}')
              from public.audit_log
             where org_id = '{{world.Org:D}}' and action = '{{action}}'
             order by seq desc limit 1
            """);
        row.ShouldNotBeNullOrEmpty($"an audit row for {action} must exist");

        var parts = row.Split('|', 5);
        using var metadata = JsonDocument.Parse(parts[4]);
        var root = metadata.RootElement;
        return new AuditEntry(
            parts[0],
            parts[1],
            parts[2],
            parts[3],
            root.TryGetProperty("provider", out var provider) ? provider.GetString() : null,
            root.TryGetProperty("status", out var status) ? status.GetString() : null,
            root.TryGetProperty("reason", out var reason) ? reason.GetString() : null);
    }

    private sealed record AuditEntry(
        string ActorType,
        string ActorId,
        string ObjectType,
        string ObjectId,
        string? Provider,
        string? Status,
        string? Reason);
}
