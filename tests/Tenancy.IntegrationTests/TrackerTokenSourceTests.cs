using System.Collections.Concurrent;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Trackers.Application;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.TrackerTestSupport;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The token source on the real database with a scripted provider: one refresh across concurrent callers, revoked
/// grants that stop further provider calls, outages that leave the grant intact, disconnects during the call, and the
/// stored token returned without any provider call.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerTokenSourceTests
{
    private static readonly string[] Scopes = ["read:jira-work", "offline_access"];

    private readonly PostgresTenancyFixture _fixture;

    public TrackerTokenSourceTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Get_ExpiredTokenWithConcurrentCallers_RefreshesOnceAndAllGetTheNewToken()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var ct = TestContext.Current.CancellationToken;
        var clock = Clock();
        var connection = await world.CreatedAsync(clock, Expired(world, clock));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new FakeRefreshProvider
        {
            OnRefresh = async (_, _, token) =>
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
                return new TrackerRefreshResult.Refreshed(new TrackerToken(
                    "access-new", "refresh-new", clock.GetUtcNow() + TimeSpan.FromHours(1), Scopes));
            },
        };

        // Each caller is "decided" once it either tried the claim or came back for a second lock after finding it busy,
        // so every caller has reached the claim path before the provider is released.
        var decided = new ConcurrentDictionary<int, bool>();
        var allDecided = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callerId = new AsyncLocal<int>();
        void Decide(int id)
        {
            decided[id] = true;
            if (decided.Count == 5)
            {
                allDecided.TrySetResult();
            }
        }

        var calls = Enumerable.Range(0, 5)
            .Select(index => Task.Run(
                () =>
                {
                    callerId.Value = index;
                    return GetAsync(
                        world,
                        provider,
                        clock,
                        connection.Id,
                        rejectedToken: null,
                        ct,
                        wrap: inner => new ObservedTokenStore(
                            inner,
                            onSecondLock: () => Decide(callerId.Value),
                            onClaimTry: () => Decide(callerId.Value)));
                },
                ct))
            .ToArray();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        await allDecided.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        release.TrySetResult();

        var results = await Task.WhenAll(calls).WaitAsync(TimeSpan.FromSeconds(20), ct);

        results.ShouldAllBe(result => result is TrackerTokenResult.Usable);
        results.ShouldAllBe(result => ((TrackerTokenResult.Usable)result).AccessToken == "access-new");
        provider.Calls.ShouldBe(1);
        var protector = Protector(world);
        protector.UnprotectToken(TrackerProvider.JiraCloud, await Column(world, connection.Id, "access_token_cipher"))
            .ShouldBe("access-new");
        protector.UnprotectToken(TrackerProvider.JiraCloud, await Column(world, connection.Id, "refresh_token_cipher"))
            .ShouldBe("refresh-new");
        (await _fixture.ScalarAsync<bool>(
            world.Database,
            $"select refresh_claim_id is null and refresh_claim_until is null and state = 'active' from public.tracker_connection where id = '{connection.Id:D}'"))
            .ShouldBeTrue();
    }

    [Fact]
    public async Task Get_InvalidGrant_MarksNeedsReauthClearsTokensAudits_AndTheNextCallMakesNoProviderRequest()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var ct = TestContext.Current.CancellationToken;
        var clock = Clock();
        var connection = await world.CreatedAsync(clock, Expired(world, clock));
        var provider = new FakeRefreshProvider
        {
            OnRefresh = (_, _, _) => Task.FromResult<TrackerRefreshResult>(new TrackerRefreshResult.Revoked()),
        };

        var first = await GetAsync(world, provider, clock, connection.Id, rejectedToken: null, ct);

        first.ShouldBeOfType<TrackerTokenResult.NeedsReauth>();
        provider.Calls.ShouldBe(1);
        (await _fixture.ScalarAsync<bool>(
            world.Database,
            $"""
            select state = 'needs_reauth' and access_token_cipher is null and refresh_token_cipher is null
                   and refresh_claim_id is null and refresh_claim_until is null
              from public.tracker_connection where id = '{connection.Id:D}'
            """))
            .ShouldBeTrue();
        (await _fixture.ScalarAsync<long>(
            world.Database,
            $"""
            select count(*) from public.audit_log
             where org_id = '{world.Org:D}' and action = 'tracker.connection.needs_reauth'
               and actor_type = 'system' and actor_id = 'system'
               and object_type = 'tracker_connection' and object_id = '{connection.Id:D}'
            """))
            .ShouldBe(1);

        var second = await GetAsync(world, provider, clock, connection.Id, rejectedToken: null, ct);

        second.ShouldBeOfType<TrackerTokenResult.NeedsReauth>();
        provider.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task Get_Outage_IsUnavailableKeepsTheOldRefreshToken_AndTheNextCallRetries()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var ct = TestContext.Current.CancellationToken;
        var clock = Clock();
        var connection = await world.CreatedAsync(clock, Expired(world, clock));
        var provider = new FakeRefreshProvider
        {
            OnRefresh = (_, _, _) => Task.FromResult<TrackerRefreshResult>(new TrackerRefreshResult.Unavailable()),
        };

        var first = await GetAsync(world, provider, clock, connection.Id, rejectedToken: null, ct);

        first.ShouldBeOfType<TrackerTokenResult.Unavailable>();
        provider.Calls.ShouldBe(1);
        var protector = Protector(world);
        protector.UnprotectToken(TrackerProvider.JiraCloud, await Column(world, connection.Id, "refresh_token_cipher"))
            .ShouldBe("refresh-old");
        (await _fixture.ScalarAsync<bool>(
            world.Database,
            $"select state = 'active' and refresh_claim_id is null and token_expires_at < now() from public.tracker_connection where id = '{connection.Id:D}'"))
            .ShouldBeTrue();

        provider.OnRefresh = (_, _, _) => Task.FromResult<TrackerRefreshResult>(new TrackerRefreshResult.Refreshed(
            new TrackerToken("access-new", null, clock.GetUtcNow() + TimeSpan.FromHours(1), Scopes)));
        var second = await GetAsync(world, provider, clock, connection.Id, rejectedToken: null, ct);

        second.ShouldBeOfType<TrackerTokenResult.Usable>().AccessToken.ShouldBe("access-new");
        provider.Calls.ShouldBe(2);
        protector.UnprotectToken(TrackerProvider.JiraCloud, await Column(world, connection.Id, "refresh_token_cipher"))
            .ShouldBe("refresh-old");
    }

    [Fact]
    public async Task Get_DisconnectedDuringTheProviderCall_StoresNothing()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var ct = TestContext.Current.CancellationToken;
        var clock = Clock();
        var connection = await world.CreatedAsync(clock, Expired(world, clock));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new FakeRefreshProvider
        {
            OnRefresh = async (_, _, token) =>
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
                return new TrackerRefreshResult.Refreshed(new TrackerToken(
                    "access-new", "refresh-new", clock.GetUtcNow() + TimeSpan.FromHours(1), Scopes));
            },
        };

        var call = Task.Run(() => GetAsync(world, provider, clock, connection.Id, rejectedToken: null, ct), ct);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        (await world.WithStoreAsync(clock, (store, token) => store.DisconnectAsync(world.Project, connection.Id, token)))
            .ShouldBeTrue();
        release.TrySetResult();

        var result = await call.WaitAsync(TimeSpan.FromSeconds(10), ct);

        result.ShouldBeOfType<TrackerTokenResult.Gone>();
        provider.Calls.ShouldBe(1);
        (await _fixture.ScalarAsync<bool>(
            world.Database,
            $"""
            select state = 'disconnected' and access_token_cipher is null and refresh_token_cipher is null
                   and refresh_claim_id is null and refresh_claim_until is null
              from public.tracker_connection where id = '{connection.Id:D}'
            """))
            .ShouldBeTrue();
    }

    [Fact]
    public async Task Get_ValidToken_ReturnsItWithNoProviderRequest()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var ct = TestContext.Current.CancellationToken;
        var clock = Clock();
        var connection = await world.CreatedAsync(clock, Future(world, clock, TimeSpan.FromMinutes(5)));
        var provider = new FakeRefreshProvider();

        var result = await GetAsync(world, provider, clock, connection.Id, rejectedToken: null, ct);

        result.ShouldBeOfType<TrackerTokenResult.Usable>().AccessToken.ShouldBe("access-old");
        provider.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task Get_TokenExpiringInsideTheSkew_IsRefreshed_WhileOnePastItIsNot()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var ct = TestContext.Current.CancellationToken;
        var clock = Clock();
        var near = await world.CreatedAsync(clock, Future(world, clock, TimeSpan.FromSeconds(59)));
        var far = await world.CreatedAsync(clock, Future(
            world, clock, TimeSpan.FromMinutes(2), project: world.OtherProject, access: "access-far", refresh: "refresh-far"));
        var provider = new FakeRefreshProvider
        {
            OnRefresh = (_, _, _) => Task.FromResult<TrackerRefreshResult>(new TrackerRefreshResult.Refreshed(
                new TrackerToken("access-new", "refresh-new", clock.GetUtcNow() + TimeSpan.FromHours(1), Scopes))),
        };

        var farResult = await GetAsync(world, provider, clock, far.Id, rejectedToken: null, ct, project: world.OtherProject);
        var nearResult = await GetAsync(world, provider, clock, near.Id, rejectedToken: null, ct);

        farResult.ShouldBeOfType<TrackerTokenResult.Usable>().AccessToken.ShouldBe("access-far");
        nearResult.ShouldBeOfType<TrackerTokenResult.Usable>().AccessToken.ShouldBe("access-new");
        provider.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task Get_RejectedToken_RefreshesOnlyWhenItEqualsTheStoredAccessToken()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var ct = TestContext.Current.CancellationToken;
        var clock = Clock();
        var connection = await world.CreatedAsync(clock, Future(world, clock, TimeSpan.FromMinutes(5)));
        var provider = new FakeRefreshProvider
        {
            OnRefresh = (_, _, _) => Task.FromResult<TrackerRefreshResult>(new TrackerRefreshResult.Refreshed(
                new TrackerToken("access-new", "refresh-new", clock.GetUtcNow() + TimeSpan.FromHours(1), Scopes))),
        };

        var other = await GetAsync(world, provider, clock, connection.Id, rejectedToken: "some-other-token", ct);
        var rejected = await GetAsync(world, provider, clock, connection.Id, rejectedToken: "access-old", ct);

        other.ShouldBeOfType<TrackerTokenResult.Usable>().AccessToken.ShouldBe("access-old");
        rejected.ShouldBeOfType<TrackerTokenResult.Usable>().AccessToken.ShouldBe("access-new");
        provider.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task Get_CancelledDuringTheProviderCall_StoresTheRotatedPairThenPropagates()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var ct = TestContext.Current.CancellationToken;
        var clock = Clock();
        var connection = await world.CreatedAsync(clock, Expired(world, clock));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var providerToken = new CancellationToken(canceled: true);
        var provider = new FakeRefreshProvider
        {
            OnRefresh = async (_, _, token) =>
            {
                providerToken = token;
                entered.TrySetResult();

                // The provider call ignores the caller's cancellation, so only the release answers it.
                await release.Task.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
                return new TrackerRefreshResult.Refreshed(new TrackerToken(
                    "access-new", "refresh-new", clock.GetUtcNow() + TimeSpan.FromHours(1), Scopes));
            },
        };
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var call = Task.Run(() => GetAsync(world, provider, clock, connection.Id, rejectedToken: null, caller.Token), ct);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        await caller.CancelAsync();
        release.TrySetResult();

        await Should.ThrowAsync<OperationCanceledException>(() => call.WaitAsync(TimeSpan.FromSeconds(10), ct));
        providerToken.CanBeCanceled.ShouldBeFalse();
        provider.Calls.ShouldBe(1);
        var protector = Protector(world);
        protector.UnprotectToken(TrackerProvider.JiraCloud, await Column(world, connection.Id, "access_token_cipher"))
            .ShouldBe("access-new");
        protector.UnprotectToken(TrackerProvider.JiraCloud, await Column(world, connection.Id, "refresh_token_cipher"))
            .ShouldBe("refresh-new");
        (await _fixture.ScalarAsync<bool>(
            world.Database,
            $"select refresh_claim_id is null and refresh_claim_until is null and state = 'active' from public.tracker_connection where id = '{connection.Id:D}'"))
            .ShouldBeTrue();
    }

    private static NewTrackerConnection Expired(RequirementTestWorld world, FakeTimeProvider clock) =>
        NewConnection(world, access: "access-old", refresh: "refresh-old") with
        {
            ExpiresAt = clock.GetUtcNow() - TimeSpan.FromMinutes(1),
        };

    private static NewTrackerConnection Future(
        RequirementTestWorld world, FakeTimeProvider clock, TimeSpan lifetime,
        Guid? project = null, string access = "access-old", string refresh = "refresh-old") =>
        NewConnection(world, access: access, refresh: refresh, project: project) with
        {
            ExpiresAt = clock.GetUtcNow() + lifetime,
        };

    private static async Task<TrackerTokenResult> GetAsync(
        RequirementTestWorld world, FakeRefreshProvider provider, FakeTimeProvider clock,
        Guid connectionId, string? rejectedToken, CancellationToken ct,
        Guid? project = null, Func<ITrackerTokenStore, ITrackerTokenStore>? wrap = null)
    {
        await using var services = world.Api.Services.CreateAsyncScope();
        var sp = services.ServiceProvider;
        ITrackerTokenStore store = new TrackerConnectionStore(
            sp.GetRequiredService<ITenantDb>(),
            sp.GetRequiredService<ITenantScopeAccessor>(),
            new TrackerTokenProtector(sp.GetRequiredService<IDataProtectionProvider>()),
            clock);
        store = wrap is null ? store : wrap(store);
        var source = new TrackerTokenSource(
            store,
            provider,
            sp.GetRequiredService<ITenantScopeFactory>(),
            sp.GetRequiredService<ITenantDb>(),
            sp.GetRequiredService<IAuditTrail>(),
            clock);
        return await source.GetAsync(world.Org, project ?? world.Project, connectionId, rejectedToken, ct);
    }

    /// <summary>Wraps the real token store so the test sees which callers reached the refresh claim and when.</summary>
    private sealed class ObservedTokenStore(ITrackerTokenStore inner, Action onSecondLock, Action onClaimTry) : ITrackerTokenStore
    {
        private int _locks;

        public async Task<TrackerTokenRow?> LockForRefreshAsync(Guid projectId, Guid connectionId, CancellationToken ct)
        {
            var row = await inner.LockForRefreshAsync(projectId, connectionId, ct).ConfigureAwait(false);
            if (Interlocked.Increment(ref _locks) >= 2)
            {
                // A second lock means the first one found the claim held, so this caller went through the busy wait.
                onSecondLock();
            }

            return row;
        }

        public Task<bool> TryClaimRefreshAsync(
            Guid projectId, Guid connectionId, Guid claimId, DateTimeOffset now, DateTimeOffset until, CancellationToken ct)
        {
            onClaimTry();
            return inner.TryClaimRefreshAsync(projectId, connectionId, claimId, now, until, ct);
        }

        public Task<bool> StoreRefreshedAsync(
            Guid projectId, Guid connectionId, TrackerProvider provider, Guid claimId,
            string accessToken, string refreshToken, DateTimeOffset? expiresAt, IReadOnlyList<string> grantedScopes,
            CancellationToken ct) =>
            inner.StoreRefreshedAsync(projectId, connectionId, provider, claimId, accessToken, refreshToken, expiresAt, grantedScopes, ct);

        public Task<bool> MarkNeedsReauthAsync(Guid projectId, Guid connectionId, Guid? claimId, CancellationToken ct) =>
            inner.MarkNeedsReauthAsync(projectId, connectionId, claimId, ct);

        public Task ClearRefreshClaimAsync(Guid projectId, Guid connectionId, Guid claimId, CancellationToken ct) =>
            inner.ClearRefreshClaimAsync(projectId, connectionId, claimId, ct);
    }

    private Task<string> Column(RequirementTestWorld world, Guid id, string column) =>
        _fixture.ScalarAsync<string>(world.Database, $"select {column} from public.tracker_connection where id = '{id:D}'");

    private sealed class FakeRefreshProvider : ITrackerProviderClient
    {
        private int _calls;

        public Func<TrackerProvider, string, CancellationToken, Task<TrackerRefreshResult>> OnRefresh { get; set; } =
            (_, _, _) => Task.FromResult<TrackerRefreshResult>(new TrackerRefreshResult.Unavailable());

        public int Calls => Volatile.Read(ref _calls);

        public bool IsConfigured(TrackerProvider provider) => true;

        public string RedirectUri(TrackerProvider provider) => "https://evidgate.test/callback";

        public string Authorize(TrackerProvider provider, string state, string? pkceVerifier, bool write) => "https://tracker.test/authorize";

        public Task<TrackerToken?> ExchangeAsync(TrackerProvider provider, string code, string? pkceVerifier, bool write, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<TrackerRefreshResult> RefreshAsync(TrackerProvider provider, string refreshToken, bool write, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return OnRefresh(provider, refreshToken, cancellationToken);
        }
    }
}
