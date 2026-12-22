using System.Net;
using System.Text;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Trackers.Application;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.TrackerTestSupport;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The token source over the real provider client: a refresh body cut mid-read is an unavailability, so the grant
/// stays intact and the refresh claim is cleared for the next caller.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerTokenRefreshClaimTests
{
    private readonly PostgresTenancyFixture _fixture;

    public TrackerTokenRefreshClaimTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Get_BodyCutMidRead_IsUnavailableKeepsThePair_AndClearsTheClaim()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var ct = TestContext.Current.CancellationToken;
        var clock = Clock();
        var connection = await world.CreatedAsync(clock, NewConnection(world, access: "access-old", refresh: "refresh-old") with
        {
            ExpiresAt = clock.GetUtcNow() - TimeSpan.FromMinutes(1),
        });
        using var handler = new CutRefreshHandler();
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var provider = new TrackerProviderClient(
            client,
            Options.Create(new JiraCloudTrackerOptions
            {
                ClientId = "client",
                ClientSecret = "client-secret",
                RedirectUri = "https://evidgate.test/callback",
            }),
            Options.Create(new LinearTrackerOptions()),
            clock);

        await using var services = world.Api.Services.CreateAsyncScope();
        var sp = services.ServiceProvider;
        var store = new TrackerConnectionStore(
            sp.GetRequiredService<ITenantDb>(),
            sp.GetRequiredService<ITenantScopeAccessor>(),
            new TrackerTokenProtector(sp.GetRequiredService<IDataProtectionProvider>()),
            clock);
        var source = new TrackerTokenSource(
            store,
            provider,
            sp.GetRequiredService<ITenantScopeFactory>(),
            sp.GetRequiredService<ITenantDb>(),
            sp.GetRequiredService<IAuditTrail>(),
            clock);

        var result = await source.GetAsync(world.Org, world.Project, connection.Id, rejectedToken: null, ct);

        result.ShouldBeOfType<TrackerTokenResult.Unavailable>();
        handler.Calls.ShouldBe(1);
        handler.ReadAttempted.ShouldBeTrue();
        var protector = Protector(world);
        protector.UnprotectToken(TrackerProvider.JiraCloud, await ColumnAsync(world, connection.Id, "access_token_cipher"))
            .ShouldBe("access-old");
        protector.UnprotectToken(TrackerProvider.JiraCloud, await ColumnAsync(world, connection.Id, "refresh_token_cipher"))
            .ShouldBe("refresh-old");
        (await _fixture.ScalarAsync<bool>(
            world.Database,
            $"select state = 'active' and refresh_claim_id is null and refresh_claim_until is null from public.tracker_connection where id = '{connection.Id:D}'"))
            .ShouldBeTrue();
    }

    private Task<string> ColumnAsync(RequirementTestWorld world, Guid id, string column) =>
        _fixture.ScalarAsync<string>(world.Database, $"select {column} from public.tracker_connection where id = '{id:D}'");

    /// <summary>Answers 200 with a JSON body whose stream yields a prefix and then drops the connection.</summary>
    private sealed class CutRefreshHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        public bool ReadAttempted { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var stream = new CutStream(() => ReadAttempted = true);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(stream),
            });
        }
    }

    private sealed class CutStream(Action onRead) : MemoryStream
    {
        private bool _first = true;

        public override bool CanSeek => false;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            onRead();
            if (_first)
            {
                _first = false;
                var partial = Encoding.UTF8.GetBytes("{\"access_token\":\"access-cut");
                partial.AsSpan().CopyTo(buffer.Span);
                return partial.Length;
            }

            await Task.Yield();
            throw new IOException("connection reset mid-body");
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("connection reset mid-body");
    }
}
