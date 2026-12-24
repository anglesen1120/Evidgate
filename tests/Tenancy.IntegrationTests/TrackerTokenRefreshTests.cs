using System.Net;
using System.Text.Json;
using Evidgate.Modules.Authoring.Trackers.Application;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The refresh grant of the provider client over a stub transport: request format per provider, the only answer that
/// counts as revoked (<c>invalid_grant</c>), every other failure as unavailable, the deadline and caller cancellation.
/// </summary>
public sealed class TrackerTokenRefreshTests
{
    [Theory]
    [InlineData(nameof(TrackerProvider.JiraCloud), "https://auth.atlassian.com/oauth/token", "application/json")]
    [InlineData(nameof(TrackerProvider.Linear), "https://api.linear.app/oauth/token", "application/x-www-form-urlencoded")]
    public async Task Refresh_SendsTheRefreshGrantInProviderFormat_AndParsesTheNewPair(
        string providerName, string url, string mediaType)
    {
        var provider = Enum.Parse<TrackerProvider>(providerName);
        var scope = provider == TrackerProvider.Linear ? "read" : "read:jira-work offline_access";
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero));
        using var handler = new RefreshStubHandler(HttpStatusCode.OK, JsonSerializer.Serialize(new
        {
            access_token = "access-new",
            refresh_token = "refresh-new",
            scope,
            expires_in = 3600,
        }));
        using var client = new HttpClient(handler);

        var result = await Provider(client, clock).RefreshAsync(provider, "refresh-old", false, TestContext.Current.CancellationToken);

        var refreshed = result.ShouldBeOfType<TrackerRefreshResult.Refreshed>();
        refreshed.Token.AccessToken.ShouldBe("access-new");
        refreshed.Token.RefreshToken.ShouldBe("refresh-new");
        string.Join(' ', refreshed.Token.GrantedScopes).ShouldBe(scope);
        refreshed.Token.ExpiresAt.ShouldBe(clock.GetUtcNow().AddSeconds(3600));
        handler.Calls.ShouldBe(1);
        handler.Uri.ShouldBe(new Uri(url));
        handler.ContentType.ShouldBe(mediaType);
        if (provider == TrackerProvider.Linear)
        {
            var form = QueryHelpers.ParseQuery(handler.Body);
            form["grant_type"].ToString().ShouldBe("refresh_token");
            form["refresh_token"].ToString().ShouldBe("refresh-old");
            form["client_id"].ToString().ShouldBe("client");
            form["client_secret"].ToString().ShouldBe("client-secret");
        }
        else
        {
            using var body = JsonDocument.Parse(handler.Body);
            body.RootElement.GetProperty("grant_type").GetString().ShouldBe("refresh_token");
            body.RootElement.GetProperty("refresh_token").GetString().ShouldBe("refresh-old");
            body.RootElement.GetProperty("client_id").GetString().ShouldBe("client");
            body.RootElement.GetProperty("client_secret").GetString().ShouldBe("client-secret");
        }
    }

    [Theory]
    [InlineData(nameof(TrackerProvider.JiraCloud), HttpStatusCode.Forbidden)]
    [InlineData(nameof(TrackerProvider.JiraCloud), HttpStatusCode.BadRequest)]
    [InlineData(nameof(TrackerProvider.Linear), HttpStatusCode.BadRequest)]
    [InlineData(nameof(TrackerProvider.Linear), HttpStatusCode.Forbidden)]
    public async Task Refresh_InvalidGrantAnswer_IsRevoked(string providerName, HttpStatusCode status)
    {
        var provider = Enum.Parse<TrackerProvider>(providerName);
        using var handler = new RefreshStubHandler(status, "{\"error\":\"invalid_grant\",\"error_description\":\"Unknown or invalid refresh token.\"}");
        using var client = new HttpClient(handler);

        var result = await Provider(client).RefreshAsync(provider, "refresh-old", false, TestContext.Current.CancellationToken);

        result.ShouldBeOfType<TrackerRefreshResult.Revoked>();
        handler.Calls.ShouldBe(1);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "{\"error\":\"server_error\"}")]
    [InlineData(HttpStatusCode.BadRequest, "{\"error\":\"invalid_client\"}")]
    [InlineData(HttpStatusCode.BadRequest, "not-json")]
    [InlineData(HttpStatusCode.OK, "{\"error\":\"invalid_grant\"}")]
    [InlineData(HttpStatusCode.OK, "{\"access_token\":\"token-canary\",\"scope\":\"read write\"}")]
    [InlineData(HttpStatusCode.OK, "{\"access_token\":\"token-canary\"")]
    public async Task Refresh_OtherFailures_AreUnavailableNeverRevoked(HttpStatusCode status, string body)
    {
        using var handler = new RefreshStubHandler(status, body);
        using var client = new HttpClient(handler);

        var result = await Provider(client).RefreshAsync(TrackerProvider.Linear, "refresh-old", false, TestContext.Current.CancellationToken);

        result.ShouldBeOfType<TrackerRefreshResult.Unavailable>();
        handler.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task Refresh_MissingNewRefreshToken_ReturnsNoRefreshToken()
    {
        using var handler = new RefreshStubHandler(HttpStatusCode.OK, "{\"access_token\":\"access-new\",\"scope\":\"read\"}");
        using var client = new HttpClient(handler);

        var result = await Provider(client).RefreshAsync(TrackerProvider.Linear, "refresh-old", false, TestContext.Current.CancellationToken);

        result.ShouldBeOfType<TrackerRefreshResult.Refreshed>().Token.RefreshToken.ShouldBeNull();
    }

    [Fact]
    public async Task Refresh_UnconfiguredProvider_IsUnavailableWithoutARequest()
    {
        using var handler = new RefreshStubHandler();
        using var client = new HttpClient(handler);
        var sut = new TrackerProviderClient(
            client, Options.Create(new JiraCloudTrackerOptions()), Options.Create(new LinearTrackerOptions()), TimeProvider.System);

        var result = await sut.RefreshAsync(TrackerProvider.Linear, "refresh-old", false, TestContext.Current.CancellationToken);

        result.ShouldBeOfType<TrackerRefreshResult.Unavailable>();
        handler.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task Refresh_StallingBody_DeadlineIsUnavailableWithoutCancellingCaller()
    {
        using var stream = new RefreshStallingStream();
        using var handler = new RefreshStubHandler(responseStream: stream);
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var caller = new CancellationTokenSource();
        var clock = new FakeTimeProvider();
        var refresh = Provider(client, clock).RefreshAsync(TrackerProvider.Linear, "refresh-old", false, caller.Token);
        await stream.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        refresh.IsCompleted.ShouldBeFalse();

        clock.Advance(TrackerProviderClient.Deadline + TimeSpan.FromSeconds(1));

        (await refresh.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken))
            .ShouldBeOfType<TrackerRefreshResult.Unavailable>();
        stream.ReadToken.IsCancellationRequested.ShouldBeTrue();
        caller.IsCancellationRequested.ShouldBeFalse();
        handler.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task Refresh_StallingBody_CallerCancellationPropagates()
    {
        using var stream = new RefreshStallingStream();
        using var handler = new RefreshStubHandler(responseStream: stream);
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var caller = new CancellationTokenSource();
        var refresh = Provider(client, new FakeTimeProvider()).RefreshAsync(TrackerProvider.Linear, "refresh-old", false, caller.Token);
        await stream.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        await caller.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => refresh.WaitAsync(TimeSpan.FromSeconds(5)));
        stream.ReadToken.IsCancellationRequested.ShouldBeTrue();
    }

    [Fact]
    public async Task Refresh_BodyCutMidRead_IsUnavailableNeverRevoked()
    {
        using var stream = new CutBodyStream();
        using var handler = new RefreshStubHandler(responseStream: stream);
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var caller = new CancellationTokenSource();

        var result = await Provider(client).RefreshAsync(TrackerProvider.Linear, "refresh-old", false, caller.Token);

        result.ShouldBeOfType<TrackerRefreshResult.Unavailable>();
        handler.Calls.ShouldBe(1);
        stream.ReadAttempted.ShouldBeTrue();
        caller.IsCancellationRequested.ShouldBeFalse();
    }

    private static TrackerProviderClient Provider(HttpClient client, TimeProvider? clock = null) => new(
        client,
        Options.Create(new JiraCloudTrackerOptions { ClientId = "client", ClientSecret = "client-secret", RedirectUri = "https://evidgate.test/v1/tracker-connections/jira_cloud/callback" }),
        Options.Create(new LinearTrackerOptions { ClientId = "client", ClientSecret = "client-secret", RedirectUri = "https://evidgate.test/v1/tracker-connections/linear/callback" }),
        clock ?? TimeProvider.System);

    /// <summary>Yields a partial body and then drops the connection mid-read.</summary>
    private sealed class CutBodyStream : MemoryStream
    {
        private bool _first = true;

        public bool ReadAttempted { get; private set; }

        public override bool CanSeek => false;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadAttempted = true;
            if (_first)
            {
                _first = false;
                var partial = "{\"access_token\":\"access-cut"u8;
                partial.CopyTo(buffer.Span);
                return partial.Length;
            }

            await Task.Yield();
            throw new IOException("connection reset mid-body");
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("connection reset mid-body");
    }

    private sealed class RefreshStallingStream : MemoryStream
    {
        public override bool CanSeek => false;

        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationToken ReadToken { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadToken = cancellationToken;
            ReadStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    private sealed class RefreshStubHandler(
        HttpStatusCode status = HttpStatusCode.OK,
        string body = "{}",
        Stream? responseStream = null) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        public string Body { get; private set; } = "";

        public Uri? Uri { get; private set; }

        public string? ContentType { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Uri = request.RequestUri;
            ContentType = request.Content?.Headers.ContentType?.MediaType;
            Body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            var response = new HttpResponseMessage(status)
            {
                Content = responseStream is null ? new StringContent(body) : new StreamContent(responseStream),
            };
            response.Headers.Location = new Uri("https://evil.test/collect");
            return response;
        }
    }
}
