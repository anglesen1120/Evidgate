using System.Net;
using Evidgate.Testing;
using Identity.IntegrationTests.Login.Completion;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.SignUp.SignUpTestWorld;

namespace Identity.IntegrationTests.SignUp;

/// <summary>Many callbacks arriving together: one account never gets two workspaces and the ceiling never slips.</summary>
[Trait("Category", "Docker")]
public sealed class SignUpCrowdTests(DatabaseFixture fixture)
{
    private sealed record Answer(HttpStatusCode Status, bool SignedIn, string Body);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Callback_TwentyAtOnceForOneNewAccount_SignsAllInWithOneWorkspace()
    {
        await using var world = await CreateReadyAsync(fixture);

        var answers = await ArriveTogetherAsync(world, 20);

        answers.ShouldAllBe(answer => answer.Status == HttpStatusCode.Found && answer.SignedIn);
        (await MadeAsync(world)).ShouldBe("1,1,1,1,1,1,2,1");
    }

    [Fact]
    public async Task Callback_FiftyAccountsAtOnceAtACeilingOfTen_MakesTenAndLeavesNothingOfTheRest()
    {
        await using var world = await CreateReadyAsync(fixture, maxTotal: 10);
        var arrivals = 0;
        world.Provider.OnComplete = _ =>
        {
            var n = Interlocked.Increment(ref arrivals);

            return Task.FromResult(LoginCompletionTestHost.IdentityProvider(
                LoginCompletionTestHost.Google, "crowd-" + n, $"crowd-{n}@example.test").Result);
        };

        var answers = await ArriveTogetherAsync(world, 50);

        answers.Count(answer => answer.Status == HttpStatusCode.Found && answer.SignedIn).ShouldBe(10);
        var refused = answers.Where(answer => answer.Status == HttpStatusCode.Conflict).ToArray();
        refused.Length.ShouldBe(40);
        refused.ShouldAllBe(answer => answer.Body.Contains("\"code\":\"sign_up_full\"", StringComparison.Ordinal));
        (await MadeAsync(world)).ShouldBe("10,10,10,10,10,10,20,10");
        (await world.ScalarAsync<long>(
            "select count(*) from public.audit_log a where not exists "
            + "(select 1 from public.self_signup s where s.org_id = a.org_id)")).ShouldBe(0);
    }

    /// <summary>Starts that many sign-ups one by one, then returns all their callbacks at the same time.</summary>
    private static async Task<IReadOnlyList<Answer>> ArriveTogetherAsync(SignUpTestWorld world, int count)
    {
        var pending = new List<(string, string)>(count);
        for (var i = 0; i < count; i++)
        {
            pending.Add(await world.BeginAsync());
        }

        var responses = await Task.WhenAll(pending.Select(world.CallbackAsync).ToArray());
        var answers = new List<Answer>(count);
        foreach (var response in responses)
        {
            using (response)
            {
                answers.Add(new Answer(
                    response.StatusCode,
                    LoginCompletionTestHost.SessionCookies(response).Count > 0,
                    await response.Content.ReadAsStringAsync(Token)));
            }
        }

        return answers;
    }

    /// <summary>
    /// Organizations, users, identities, projects, memberships, self sign-ups, acceptances and plan assignments of
    /// a database that started with none.
    /// </summary>
    private static Task<string> MadeAsync(SignUpTestWorld world) =>
        world.ScalarAsync<string>(
            """
            select concat_ws(',',
              (select count(*) from public.organization), (select count(*) from public."user"),
              (select count(*) from public.user_identity), (select count(*) from public.project),
              (select count(*) from public.membership), (select count(*) from public.self_signup),
              (select count(*) from public.legal_acceptance), (select count(*) from public.usage_plan_assignment))
            """);
}
