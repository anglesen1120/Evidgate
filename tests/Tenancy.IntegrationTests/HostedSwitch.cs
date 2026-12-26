using System.Security.Cryptography;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The platform switch from the tests' side: a signed-in operator's session, the database command the operator route
/// runs, and the lock waits that order it against a claim.
/// </summary>
internal static class HostedSwitch
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>An operator who signed in just now; answers the stored hash of the session.</summary>
    internal static async Task<byte[]> SignInAsync(HostedRunWorld hosted)
    {
        var operatorId = Guid.CreateVersion7();
        var hash = RandomNumberGenerator.GetBytes(32);
        await hosted.Fixture.ExecuteAsync(
            hosted.Database,
            $"""
             insert into public.platform_operator (id, issuer, subject)
             values ('{operatorId:D}', 'https://idp.example.test', '{operatorId:D}');
             insert into public.platform_operator_session (operator_id, token_hash, idle_expires_at, absolute_expires_at)
             values ('{operatorId:D}', decode('{Convert.ToHexString(hash)}', 'hex'),
                     now() + interval '30 minutes', now() + interval '8 hours')
             """);
        return hash;
    }

    /// <summary>Stops or opens on <paramref name="connection"/>, inside its transaction when one is open.</summary>
    internal static async Task SetAsync(NpgsqlConnection connection, byte[] session, bool open)
    {
        await using var command = new NpgsqlCommand(
            "select outcome from evidgate.hosted_execution_switch_set_operator(array[@session], @open, 'drill', "
            + "coalesce((select version from public.hosted_execution_switch), 0), null)",
            connection);
        command.Parameters.AddWithValue("session", session);
        command.Parameters.AddWithValue("open", open);
        (await command.ExecuteScalarAsync(Token)).ShouldBe("set");
    }

    internal static async Task SetAsync(HostedRunWorld hosted, byte[] session, bool open)
    {
        await using var connection = await hosted.Fixture.OpenSuperuserAsync(hosted.Database);
        await SetAsync(connection, session, open);
    }

    /// <summary>
    /// Waits until a backend queues for an advisory lock of the hosted lock space: the switch (one key) or one
    /// organization's slots (two keys). Returns early when <paramref name="racing"/> finishes without queueing.
    /// </summary>
    internal static async Task WaitForWaiterAsync(HostedRunWorld hosted, bool switchLock, Task racing)
    {
        var where = switchLock ? "classid = 0 and objid = 7425 and objsubid = 1" : "classid = 7425 and objsubid = 2";
        for (var attempt = 0; attempt < 100 && !racing.IsCompleted; attempt++)
        {
            var waiting = await hosted.Fixture.ScalarAsync<long>(
                hosted.Database,
                "select count(*) from pg_locks where locktype = 'advisory' and not granted and database = "
                + $"(select oid from pg_database where datname = current_database()) and {where}");
            if (waiting > 0)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(30), Token);
        }

        racing.IsCompleted.ShouldBeTrue("nothing queued for the lock and the racing call did not finish");
    }
}
