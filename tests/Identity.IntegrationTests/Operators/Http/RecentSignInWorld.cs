using System.Net;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Identity.Login.Settings;
using Evidgate.Testing;
using Identity.IntegrationTests.Login.Google;
using Shouldly;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// One database with the fake provider and the fake token endpoint behind a host, and two operators signed in:
/// <see cref="Old"/> is the one a test ages, <see cref="Fresh"/> a second sign-in for positive controls.
/// </summary>
internal sealed class RecentSignInWorld : IAsyncDisposable
{
    private readonly Dictionary<string, string> _publishedIds = new(StringComparer.Ordinal);

    private RecentSignInWorld(
        SettingsWorld world, SignInRig rig, OperatorHttpTestHost host, SettingsActor old, SettingsActor fresh, FakeProviderHandler handler)
    {
        World = world;
        Rig = rig;
        Host = host;
        Old = old;
        Fresh = fresh;
        Handler = handler;
    }

    internal SettingsWorld World { get; }

    internal SignInRig Rig { get; }

    internal OperatorHttpTestHost Host { get; }

    internal SettingsActor Old { get; }

    internal SettingsActor Fresh { get; }

    internal FakeProviderHandler Handler { get; }

    internal SignInTokenEndpoint Endpoint => Rig.Endpoint;

    internal static async Task<RecentSignInWorld> CreateAsync(DatabaseFixture fixture, bool apply = false)
    {
        var world = await SettingsWorld.CreateAsync(fixture);
        var rig = new SignInRig(world);
        var extra = AiSettingsDefaults.Config(AiSettingsDefaults.Marker("env"));
        extra["EVIDGATE:Healing:Apply"] = apply ? "true" : "false";
        var handler = new FakeProviderHandler();
        var host = rig.NewHost(extra: extra, configure: services => services.UseFakeProvider(handler));
        var old = await world.SignInOperatorAsync(host);
        var fresh = await world.SignInOperatorAsync(host);
        return new RecentSignInWorld(world, rig, host, old, fresh, handler);
    }

    internal Task<SettingsActor> SignInFreshAsync() => World.SignInOperatorAsync(Host);

    internal Task AgeAsync(SettingsActor actor, TimeSpan age) => OperatorSignInAge.AgeAsync(Host, actor.Subject, age);

    internal int OutsideRequests() => Handler.Calls.Count + Endpoint.Calls.Count;

    internal static async Task<bool> SignedInRecentlyAsync(SettingsActor actor)
    {
        var answer = await SettingsApi.SendOperatorAsync(actor, HttpMethod.Get, "/internal/operator/session");
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        return answer.Json.GetProperty("signed_in_recently").GetBoolean();
    }

    internal static async Task<SettingsAnswer> PublishAiAsync(SettingsActor actor)
    {
        var view = await AiSettingsHttp.ViewAiAsync(actor);
        view.Status.ShouldBe(HttpStatusCode.OK, view.Body);
        return await AiSettingsHttp.PublishAiAsync(
            actor,
            AiSettingsHttp.SettingsEtag(view),
            AiSettingsDefaults.NewSmall,
            AiSettingsDefaults.NewLarge,
            AiSettingsDefaults.Marker("recent"));
    }

    internal async Task<SettingsAnswer> PublishSignInAsync(SettingsActor actor, SignInProvider provider)
    {
        var clientId = provider.NewClientId("recent");
        var secret = SignInProvider.NewSecret("recent");
        Rig.Endpoint.Accept(clientId, secret);
        _publishedIds[provider.Name] = clientId;
        return await PublishSignInWithViewAsync(actor, provider, clientId, secret);
    }

    private static async Task<SettingsAnswer> PublishSignInWithViewAsync(
        SettingsActor actor, SignInProvider provider, string clientId, string secret)
    {
        var view = await SettingsApi.ViewAsync(actor, provider.Group);
        view.Status.ShouldBe(HttpStatusCode.OK, view.Body);
        return await SettingsApi.PublishAsync(
            actor, view.ETag, SignInScenario.Json(clientId, secret), provider.Group);
    }

    internal string PublishedClientId(SignInProvider provider) =>
        _publishedIds.TryGetValue(provider.Name, out var id) ? id : string.Empty;

    public async ValueTask DisposeAsync()
    {
        await Rig.DisposeAsync();
        await World.DisposeAsync();
    }

    internal async Task<RecentSnapshot> SnapshotAsync()
    {
        await using var connection = await SettingsDb.OwnerConnectionAsync(World.Database);
        var switchState = await SettingsDb.ScalarAsync<string>(
            connection,
            """
            select coalesce(string_agg(scope || ':' || coalesce(mode, '') || ':' || version::text || ':'
                                      || coalesce(reason, ''), ','), '')
              from public.healing_switch
            """);
        return new RecentSnapshot(
            await SettingsDb.StateAsync(World.Database, AiSettingsContract.Group),
            await SettingsDb.StateAsync(World.Database, AiSettingsContract.SpendGroup),
            await SettingsDb.StateAsync(World.Database, SignInSettings.GoogleGroup),
            await SettingsDb.StateAsync(World.Database, SignInSettings.EntraGroup),
            switchState,
            await SettingsDb.ScalarAsync<long>(connection, "select count(*) from public.platform_operator_audit"),
            await SettingsDb.ScalarAsync<long>(
                connection, "select count(*) from public.platform_secret_version"));
    }
}

/// <summary>Every row group and count a refused write must leave as it was.</summary>
internal sealed record RecentSnapshot(
    SettingsState Ai,
    SettingsState Spend,
    SettingsState Google,
    SettingsState Entra,
    string SwitchState,
    long Audits,
    long SecretVersions);
