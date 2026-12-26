using System.Text.Json;
using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Isolation.Tests.Api;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>How one forged task row ended.</summary>
internal sealed record ForgedRow(string State, string? Error);

/// <summary>
/// The Worker's real outbox dispatcher and consumer over the queue world, driven by hand: nothing runs until the
/// test dispatches and polls.
/// </summary>
internal sealed class BackgroundQueue : IAsyncDisposable
{
    private const string Queue = "red-team";

    // As strict as a payload can be read: an unknown or a missing member would leave a forged id unread.
    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
    };

    private readonly RedTeamFixture _red;
    private readonly IHost _host;

    private BackgroundQueue(RedTeamFixture red, IHost host) => (_red, _host) = (red, host);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal ITaskHandlerRegistry Registry => _host.Services.GetRequiredService<ITaskHandlerRegistry>();

    internal static BackgroundQueue Build(RedTeamFixture red) => new(red, red.BuildWorkerHost(builder =>
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["EVIDGATE:Tasks:DispatchDefaultQueue"] = Queue })));

    public ValueTask DisposeAsync() => ((IAsyncDisposable)_host).DisposeAsync();

    /// <summary>The payload type the registered handler binds a task row to.</summary>
    internal Type PayloadType(string taskType)
    {
        Registry.TryGet(taskType, out var invoker).ShouldBeTrue($"no handler serves {taskType}");
        return invoker!.GetType().GetGenericArguments().ShouldHaveSingleItem();
    }

    /// <summary>The payload as a row holds it, checked against the handler's own payload type.</summary>
    internal string Serialize(string taskType, object payload)
    {
        var json = JsonSerializer.Serialize(payload, Strict);
        Should.NotThrow(
            () => JsonSerializer.Deserialize(json, PayloadType(taskType), Strict),
            $"the forged {taskType} payload no longer matches the handler's: {json}");
        return json;
    }

    /// <summary>Ends all queued work, so the next dispatch and poll run only what the test forges.</summary>
    internal async Task SettleAsync()
    {
        await using var db = await _red.OpenSuperuserAsync().ConfigureAwait(false);
        await RedTeamFixture.ExecuteAsync(
            db,
            """
            update public.outbox set dispatched_at = now() where dispatched_at is null;
            update public.task set state = 'done' where state <> 'done';
            """,
            Token).ConfigureAwait(false);
    }

    /// <summary>Writes an outbox row under <paramref name="org"/>, as a producer in that org's transaction would.</summary>
    internal async Task<Guid> ForgeAsync(Guid org, string taskType, string payload)
    {
        var id = Guid.CreateVersion7();
        await using var db = await _red.OpenSuperuserAsync().ConfigureAwait(false);
        await RedTeamFixture.ExecuteAsync(
            db,
            """
            insert into public.outbox (id, org_id, aggregate_type, aggregate_id, task_type, payload, idempotency_key)
            values (@id, @org, 'red_team', @id, @type, @payload::jsonb, 'red-team-' || @id::text)
            """,
            Token,
            ("id", id),
            ("org", org),
            ("type", taskType),
            ("payload", payload)).ConfigureAwait(false);
        return id;
    }

    /// <summary>Dispatches, polls every queue the rows were routed to and answers the task row each outbox row became.</summary>
    internal async Task<IReadOnlyList<ForgedRow>> RunAsync(IReadOnlyList<Guid> outboxIds)
    {
        await _host.Services.GetRequiredService<OutboxDispatcher>().DispatchBatchAsync(Token).ConfigureAwait(false);

        await using var db = await _red.OpenSuperuserAsync().ConfigureAwait(false);
        await PollRoutedAsync(db, outboxIds).ConfigureAwait(false);
        var rows = new List<ForgedRow>(outboxIds.Count);
        foreach (var id in outboxIds)
        {
            await using var command = new NpgsqlCommand(
                "select state, last_error from public.task where idempotency_key = 'outbox:' || @id::text", db);
            command.Parameters.AddWithValue("id", id);
            await using var reader = await command.ExecuteReaderAsync(Token).ConfigureAwait(false);
            (await reader.ReadAsync(Token).ConfigureAwait(false)).ShouldBeTrue($"outbox row {id} was not dispatched");
            rows.Add(new ForgedRow(reader.GetString(0), await reader.IsDBNullAsync(1, Token).ConfigureAwait(false) ? null : reader.GetString(1)));
        }

        return rows;
    }

    // Some task types are routed to a queue of their own, and a fair-claim queue hands out one row per pass.
    private async Task PollRoutedAsync(NpgsqlConnection db, IReadOnlyList<Guid> outboxIds)
    {
        var queues = new List<string>();
        await using (var command = new NpgsqlCommand(
            "select distinct queue from public.task where idempotency_key = any(select 'outbox:' || id::text from unnest(@ids) as id)", db))
        {
            command.Parameters.AddWithValue("ids", outboxIds.ToArray());
            await using var reader = await command.ExecuteReaderAsync(Token).ConfigureAwait(false);
            while (await reader.ReadAsync(Token).ConfigureAwait(false))
            {
                queues.Add(reader.GetString(0));
            }
        }

        var consumer = _host.Services.GetRequiredService<TaskConsumer>();
        foreach (var queue in queues)
        {
            var passes = 0;
            while (await consumer.PollOnceAsync(queue, Token).ConfigureAwait(false) > 0 && ++passes < outboxIds.Count)
            {
            }
        }
    }

    /// <summary>Every tenant row of <paramref name="org"/> as text.</summary>
    internal async Task<HashSet<string>> RowsOfAsync(Guid org)
    {
        await using var db = await _red.OpenSuperuserAsync().ConfigureAwait(false);
        var rows = new HashSet<string>(StringComparer.Ordinal);
        foreach (var table in await OrgSnapshot.TenantTablesAsync(db, Token).ConfigureAwait(false))
        {
            await using var command = new NpgsqlCommand(
                $"select row_to_json(t)::text from {table.Sql} t where t.org_id = @org", db);
            command.Parameters.AddWithValue("org", org);
            await using var reader = await command.ExecuteReaderAsync(Token).ConfigureAwait(false);
            while (await reader.ReadAsync(Token).ConfigureAwait(false))
            {
                rows.Add(table.Name + " " + reader.GetString(0));
            }
        }

        return rows;
    }
}
