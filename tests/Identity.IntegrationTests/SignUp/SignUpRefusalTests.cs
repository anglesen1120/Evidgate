using System.Net;
using Evidgate.Testing;
using Identity.IntegrationTests.Login.Completion;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.SignUp.SignUpTestWorld;

namespace Identity.IntegrationTests.SignUp;

/// <summary>What is refused because nothing released matches it, or because the platform's door is not open.</summary>
[Trait("Category", "Docker")]
public sealed class SignUpRefusalTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // 'a' and 'b' are the released hashes of the terms and the privacy notice; 'c' is nobody's.
    [Theory]
    [InlineData("terms", "1.0", 'c', "vi")]
    [InlineData("terms", "9.9", 'a', "vi")]
    [InlineData("terms", "1.0", 'a', "en")]
    [InlineData("privacy", "1.0", 'c', "vi")]
    [InlineData("privacy", "9.9", 'b', "vi")]
    [InlineData("privacy", "1.0", 'b', "en")]
    public async Task Start_WithAnAcceptanceThatNamesNothingReleased_IsOutdatedAndSetsNoCookie(
        string document, string version, char hashFill, string language)
    {
        await using var world = await CreateReadyAsync(fixture);
        var rows = await world.RowsAsync();
        var hash = new string(hashFill, 64);
        var body = document == "terms"
            ? BodyOf(Terms(version, hash, language), Privacy())
            : BodyOf(Terms(), Privacy(version, hash, language));

        using var response = await world.StartAsync(body);

        await ShouldRefuseAsync(response, HttpStatusCode.UnprocessableEntity, "acceptance_outdated");
        LoginCompletionTestHost.StateCookies(response).ShouldBeEmpty();
        (await world.RowsAsync()).ShouldBe(rows);
    }

    [Fact]
    public async Task Callback_WhenTheSwitchRowIsGoneSinceTheStart_IsClosedAndWritesNothing()
    {
        await using var world = await CreateReadyAsync(fixture);
        var pending = await world.BeginAsync();
        await world.DeleteSwitchAsync();
        (await world.ScalarAsync<long>("select count(*) from public.sign_up_switch")).ShouldBe(0);
        var rows = await world.RowsAsync();

        using var response = await world.CallbackAsync(pending);

        await ShouldRefuseAsync(response, HttpStatusCode.Forbidden, "sign_up_closed");
        LoginCompletionTestHost.SessionCookies(response).ShouldBeEmpty();
        (await world.RowsAsync()).ShouldBe(rows);
    }

    [Fact]
    public async Task Callback_UnderTheDailyCeiling_CountsTheLast24HoursAndNoLonger()
    {
        await using var world = await CreateReadyAsync(fixture, maxPerDay: 1);
        using (var first = await world.SignUpAsync())
        {
            first.StatusCode.ShouldBe(HttpStatusCode.Found);
        }

        await world.AgeAdmissionsAsync(new TimeSpan(23, 59, 0));
        world.Person("person-2", "person-2@example.test");
        using (var early = await world.SignUpAsync())
        {
            await ShouldRefuseAsync(early, HttpStatusCode.Conflict, "sign_up_full");
        }

        await world.AgeAdmissionsAsync(new TimeSpan(24, 1, 0));

        using var later = await world.SignUpAsync();

        later.StatusCode.ShouldBe(HttpStatusCode.Found, await later.Content.ReadAsStringAsync(Token));
        (await world.ScalarAsync<long>("select count(*) from public.self_signup")).ShouldBe(2);
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(100, 0)]
    public async Task Callback_AtAZeroCeiling_IsFullForTheFirstPerson(int maxTotal, int maxPerDay)
    {
        await using var world = await CreateReadyAsync(fixture);
        await world.SetSwitchAsync(open: true, maxTotal, maxPerDay);
        var rows = await world.RowsAsync();

        using var response = await world.SignUpAsync();

        await ShouldRefuseAsync(response, HttpStatusCode.Conflict, "sign_up_full");
        (await world.RowsAsync()).ShouldBe(rows);
    }

    [Fact]
    public async Task Callback_ForACompanyMember_MakesOneWorkspaceAndKeepsTheOldMembership()
    {
        await using var world = await CreateReadyAsync(fixture);
        await LoginCompletionTestHost.EstablishMemberAsync(
            world.Database, world.Host, world.Client, LoginCompletionTestHost.Google, "person-1");

        using var response = await world.SignUpAsync();

        response.StatusCode.ShouldBe(HttpStatusCode.Found, await response.Content.ReadAsStringAsync(Token));
        (await world.ScalarAsync<long>(
            "select count(*) from public.membership m join public.self_signup s on s.user_id = m.user_id "
            + "where m.status = 'active'")).ShouldBe(2);
    }
}
