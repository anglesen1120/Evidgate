using System.Net;
using System.Text.Json;
using Evidgate.Modules.Identity.Login.Settings;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>A signed-in operator, one host and one sign-in provider over a dedicated migrated database.</summary>
internal sealed class SignInScenario : IAsyncDisposable
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private SignInScenario(SignInRig rig, OperatorHttpTestHost host, SettingsActor actor, SignInProvider provider)
    {
        Rig = rig;
        Host = host;
        Actor = actor;
        Provider = provider;
    }

    internal SignInRig Rig { get; }

    internal OperatorHttpTestHost Host { get; }

    internal SettingsActor Actor { get; }

    internal SignInProvider Provider { get; }

    internal DatabaseFixture Database => Rig.World.Database;

    internal HttpClient Client => Rig.CustomerClient(Host);

    internal static async Task<SignInScenario> CreateAsync(
        DatabaseFixture fixture, string provider, Dictionary<string, string?>? extra = null)
    {
        var world = await SettingsWorld.CreateAsync(fixture);
        var rig = new SignInRig(world);
        var host = rig.NewHost(extra: extra);
        var actor = await world.SignInOperatorAsync(host);
        return new SignInScenario(rig, host, actor, SignInProvider.Named(provider));
    }

    /// <summary>The PUT body for one sign-in group: the client id and an optional client secret.</summary>
    internal static string Json(string clientId, string? secret = null) =>
        JsonSerializer.Serialize(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["fields"] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [SignInSettings.ClientId] = clientId,
            },
            ["secrets"] = secret is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [SignInSettings.ClientSecret] = secret,
                },
        });

    internal Task<SettingsAnswer> ViewAsync() => SettingsApi.ViewAsync(Actor, Provider.Group);

    internal Task<SettingsAnswer> HistoryAsync() => SettingsApi.HistoryAsync(Actor, Provider.Group);

    internal Task<SettingsAnswer> PublishAsync(string? etag, string clientId, string? secret = null) =>
        SettingsApi.PublishAsync(Actor, etag, Json(clientId, secret), Provider.Group);

    /// <summary>Views the group for its ETag, then publishes a pair the fake endpoint accepts.</summary>
    internal async Task<SettingsAnswer> PublishPairAsync(string clientId, string secret)
    {
        Rig.Endpoint.Accept(clientId, secret);
        var current = await ViewAsync();
        current.Status.ShouldBe(HttpStatusCode.OK);
        var published = await PublishAsync(current.ETag, clientId, secret);
        published.Status.ShouldBe(HttpStatusCode.OK, published.Body);
        return published;
    }

    internal Task<SignInEnrollment> EnrollAsync() => Rig.EnrollAsync(Host, Provider);

    internal Task<SignInLogin> LoginAsync() => Rig.LoginAsync(Host, Provider);

    /// <summary>Asserts the next sign-in starts with <paramref name="clientId"/> and exchanges with the secret.</summary>
    internal async Task AssertLoginUsesAsync(string clientId, string secret)
    {
        var login = await LoginAsync();
        login.Start.ClientId.ShouldBe(clientId);
        login.Answer.Status.ShouldBe(HttpStatusCode.Found, login.Answer.Body);
        login.Answer.Exchange.ShouldNotBeNull();
        login.Answer.Exchange!.ClientId.ShouldBe(clientId);
        login.Answer.Exchange.Secret.ShouldBe(secret);
    }

    internal Task<SettingsState> StateAsync() => SettingsDb.StateAsync(Database, Provider.Group);

    internal Task<long> SessionCountAsync() => Rig.SessionCountAsync();

    public async ValueTask DisposeAsync()
    {
        await Rig.DisposeAsync();
        await Rig.World.DisposeAsync();
    }
}
