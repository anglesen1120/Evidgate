using Evidgate.Modules.Identity.Login;

namespace Identity.IntegrationTests.Login.Completion;

internal sealed partial class LoginCompletionTestHost
{
    /// <summary>
    /// A deployment on the test's real database whose replay store is the one thing that cannot answer: the
    /// limiter and the rest of the host keep their real stores, so the case's subject stays the callback's own
    /// outage answer and is not answered earlier by a broken rate limiter.
    /// </summary>
    internal static LoginCompletionTestHost StartWithReplayStoreOutage(
        Evidgate.Testing.DatabaseFixture fixture,
        params ILoginProvider[] providers)
    {
        ArgumentNullException.ThrowIfNull(fixture);

        return new(
            fixture.AppConnectionString,
            new LoginHostSettings
            {
                Providers = providers,
                Seams = InMemoryLoginSeams.ApplyReplayStoreOutage,
            });
    }
}
