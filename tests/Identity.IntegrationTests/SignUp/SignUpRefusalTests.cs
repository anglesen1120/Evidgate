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
    public async Task Callback_UnderTheDailyCeiling_DoesNotCountAdmissionsOfEarlierDays()
    {
        await using var world = await CreateReadyAsync(fixture, maxPerDay: 1);
        using (var first = await world.SignUpAsync())
        {
            first.StatusCode.ShouldBe(HttpStatusCode.Found);
        }

        await world.AgeAdmissionsAsync();
        world.Person("person-2", "person-2@example.test");

        using var second = await world.SignUpAsync();

        second.StatusCode.ShouldBe(HttpStatusCode.Found, await second.Content.ReadAsStringAsync(Token));
        (await world.ScalarAsync<long>("select count(*) from public.self_signup")).ShouldBe(2);
    }
}
