using System.Globalization;
using System.Reflection;
using Evidgate.Modules.Identity.Contracts;
using Npgsql;
using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>
/// The functions the tenant does not bound and that are accepted as such: what each may still answer, and which
/// product code may reach the session ones.
/// </summary>
[Collection(RedTeamSuite.Name)]
[Trait("Category", "Docker")]
public sealed class DefinersAcceptedBoundTests(RedTeamFixture red) : RedTeamTest(red)
{
    private const int MostRows = 5;

    [Fact, Attack(AttackClass.DefinerFunctions)]
    public async Task NextHostedJobs_ForAWorkerThatDoesNotExist_NamesFiveIdPairsAndNoMore()
    {
        var platform = Red.Definers.Platform;
        var reason = DefinerCatalogue.AcceptedUnbound["evidgate_resolve.next_hosted_jobs(p_worker uuid, p_claim_key text)"];
        (await ResultOfAsync("next_hosted_jobs(uuid,text)")).ShouldBe(["TABLE(org_id uuid, job_id uuid)"]);

        var own = new DefinerCall(
            "evidgate_resolve.next_hosted_jobs(@worker, @claim)", ("worker", platform.WorkerId), ("claim", platform.ClaimKey));
        (await own.RunAsync(Red, null)).ShouldContain(row => row.Contains(Red.Definers.Attacker.HostedJobId.ToString()));

        // Six jobs are queued for the call, so an empty answer cannot pass for a bounded one.
        (await CountForAnUnknownWorkerAsync()).ShouldBe(MostRows, reason);
    }

    [Theory, Attack(AttackClass.DefinerFunctions)]
    [InlineData("session_revoke_all_for_user", "TABLE(revoked_count integer)")]
    [InlineData("session_require_rotation", "TABLE(marked_count integer)")]
    public async Task SessionsOfAnotherOrgsMember_NamedByUserIdAlone_AnswerOnlyACount(string function, string result)
    {
        var reason = DefinerCatalogue.AcceptedUnbound[
            $"evidgate_resolve.{function}(p_user_id uuid, p_now timestamp with time zone)"];
        (await ResultOfAsync(function + "(uuid,timestamptz)")).ShouldBe([result]);

        // Rolled back: the other tests still need the sessions.
        var call = new DefinerCall($"evidgate_resolve.{function}(@user, now())", ("user", Red.VictimOrg.Admin.UserId));
        var answer = await call.RunAsync(Red, Red.Attacker.Id, commit: false);

        int.TryParse(answer.ShouldHaveSingleItem(), CultureInfo.InvariantCulture, out _).ShouldBeTrue(reason);
    }

    // A function that acts on any user is safe only while every caller names a member of its own tenant.
    [Fact, Attack(AttackClass.DefinerFunctions)]
    public void SessionRevocationPorts_AreTakenOnlyByTheTenantScopedHandlers()
    {
        const string commands = "Evidgate.Modules.Identity.Application.Commands.";

        var takers = Directory.EnumerateFiles(AppContext.BaseDirectory, "Evidgate*.dll")
            .SelectMany(file => Assembly.Load(Path.GetFileNameWithoutExtension(file)).GetTypes())
            .SelectMany(TakenPorts)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();

        takers.ShouldBe(
        [
            commands + "GrantRoleCommandHandler takes ISessionPrivilegeChange",
            commands + "RemoveMemberCommandHandler takes ISessionRevocation",
            commands + "RevokeRoleCommandHandler takes ISessionPrivilegeChange",
            commands + "UpdateMembershipCommandHandler takes ISessionRevocation",
        ]);
    }

    private static IEnumerable<string> TakenPorts(Type type)
    {
        const BindingFlags declared = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static
            | BindingFlags.Public | BindingFlags.NonPublic;

        return type.GetConstructors(declared).Cast<MethodBase>()
            .Concat(type.GetMethods(declared))
            .SelectMany(method => method.GetParameters())
            .SelectMany(parameter => parameter.ParameterType.GenericTypeArguments.Prepend(parameter.ParameterType))
            .Where(taken => taken == typeof(ISessionRevocation) || taken == typeof(ISessionPrivilegeChange))
            .Select(taken => $"{type.FullName} takes {taken.Name}");
    }

    private Task<string[]> ResultOfAsync(string function) =>
        new DefinerCall($"pg_catalog.pg_get_function_result('evidgate_resolve.{function}'::regprocedure)")
            .RunAsync(Red, null);

    // More queued jobs than the bound, all rolled back, so a lost limit shows and no other test sees them.
    private async Task<long> CountForAnUnknownWorkerAsync()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = await Red.OpenSuperuserAsync();
        await using var transaction = await db.BeginTransactionAsync(token);
        await using var seed = new NpgsqlCommand(
            """
            insert into public.job
                (id, org_id, run_id, shard_id, pool_id, capability_requirement, job_spec_hash, side_effecting,
                 run_namespace, state, epoch, queue_timeout_at, attempt_count, executor)
            select pg_catalog.gen_random_uuid(), j.org_id, j.run_id, 'shard-' || n, j.pool_id, j.capability_requirement,
                   j.job_spec_hash, j.side_effecting, j.run_namespace, 'queued', 0, j.queue_timeout_at,
                   j.attempt_count, j.executor
              from public.job j, pg_catalog.generate_series(9400, 9405) as n
             where j.id = @job
            """,
            db,
            transaction);
        seed.Parameters.AddWithValue("job", Red.Definers.Attacker.HostedJobId);
        (await seed.ExecuteNonQueryAsync(token)).ShouldBe(6);

        await using var count = new NpgsqlCommand(
            "set local role evidgate_app; "
                + "select count(*) from evidgate_resolve.next_hosted_jobs(pg_catalog.gen_random_uuid(), 'redteam')",
            db,
            transaction);
        return (long)(await count.ExecuteScalarAsync(token))!;
    }
}
