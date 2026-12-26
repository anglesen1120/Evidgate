using Npgsql;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>
/// Probes that run no queued work. Parallelization is off for the reason the API isolation suite has it off:
/// each world resets the cluster-global role passwords of a shared server.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RedTeamSuite : ICollectionFixture<RedTeamFixture>
{
    /// <summary>The collection name.</summary>
    public const string Name = "red-team";
}

/// <summary>Probes that run the task queue, on their own world and database.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RedTeamBackgroundSuite : ICollectionFixture<RedTeamBackgroundFixture>
{
    /// <summary>The collection name.</summary>
    public const string Name = "red-team-background";
}

/// <summary>
/// A world whose seeding leaves no queued work, so running the queue cannot write to the victim org on the
/// victim's own behalf.
/// </summary>
public sealed class RedTeamBackgroundFixture : RedTeamFixture
{
    /// <inheritdoc />
    protected override async Task SettleAsync(CancellationToken cancellationToken)
    {
        await using var db = await OpenSuperuserAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            update public.outbox set dispatched_at = now() where dispatched_at is null;
            update public.task set state = 'done' where state <> 'done';
            """,
            db);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
