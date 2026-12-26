using System.Net;
using Evidgate.Modules.Evidence.Domain;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Streaming over real sockets: limits, a client that stalls or leaves, the time limit and memory.</summary>
public sealed partial class ReportViewerTests
{
    // Larger than what the sockets and Kestrel buffer, so a client that reads nothing keeps its stream open.
    private const long Held = 64L * 1024 * 1024;

    [Fact]
    public async Task Open_PastTheStreamLimits_Is503UntilAClientLeaves()
    {
        await using var world = await StartAsync(maxStreams: 3, perOrg: 2, sockets: true);
        var large = await world.SeedLargeReportAsync(Held);
        var view = await world.ViewUrlAsync(large.Id);
        using var client = world.Client();

        var first = await world.OpenAsync(view, client, HttpCompletionOption.ResponseHeadersRead);
        var second = await world.OpenAsync(view, client, HttpCompletionOption.ResponseHeadersRead);
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);

        using (var third = await world.OpenAsync(view, client, HttpCompletionOption.ResponseHeadersRead))
        {
            third.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, "the organization holds its two");
            third.Headers.RetryAfter.ShouldNotBeNull();
        }

        // Another organization still has its own share of the process.
        await world.NewTenantAsync();
        var theirs = await world.SeedReportAsync("<p>theirs</p>"u8.ToArray(), ArtifactSensitivity.Normal);
        using (var admitted = await world.OpenAsync(await world.ViewUrlAsync(theirs.Id), client))
        {
            admitted.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // The browser goes away: the stream ends, the store object is released and the slot is free again.
        first.Dispose();
        await UntilAsync(() => world.Probe.Open == 1, "the dropped client's store stream is released");
        // The slot goes back just after the store stream, so one more request may still be refused.
        var status = HttpStatusCode.ServiceUnavailable;
        for (var attempt = 0; attempt < 50 && status == HttpStatusCode.ServiceUnavailable; attempt++)
        {
            await Task.Delay(100, Token);
            using var next = await world.OpenAsync(view, client, HttpCompletionOption.ResponseHeadersRead);
            status = next.StatusCode;
        }

        status.ShouldBe(HttpStatusCode.OK);

        second.Dispose();
        await UntilAsync(() => world.Probe.Open == 0, "every store stream is released");
    }

    [Fact]
    public async Task Open_PastTheProcessLimit_IsRefusedForAnotherOrganizationToo()
    {
        await using var world = await StartAsync(maxStreams: 1, perOrg: 1, sockets: true);
        var large = await world.SeedLargeReportAsync(Held);
        var view = await world.ViewUrlAsync(large.Id);
        using var client = world.Client();
        using var holding = await world.OpenAsync(view, client, HttpCompletionOption.ResponseHeadersRead);
        holding.StatusCode.ShouldBe(HttpStatusCode.OK);

        var org = Guid.CreateVersion7();
        var other = new Uri(
            $"https://{ContentHost}/{large.Id:D}?t="
            + world.Host.Services.GetRequiredService<Evidgate.Modules.Evidence.Application.Viewer.ViewerTokens>()
                .Issue(org, Guid.CreateVersion7(), large.Id, ArtifactKind.RawReport));
        using var refused = await world.OpenAsync(other, client);

        refused.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task Open_PastTheTimeLimit_IsCutShortAndReleasesTheStore()
    {
        await using var world = await StartAsync(timeout: 1, sockets: true);
        var large = await world.SeedLargeReportAsync(Held);
        using var client = world.Client();
        using var page = await world.OpenAsync(
            await world.ViewUrlAsync(large.Id), client, HttpCompletionOption.ResponseHeadersRead);
        page.StatusCode.ShouldBe(HttpStatusCode.OK);

        await UntilAsync(() => world.Probe.Open == 0, "the time limit releases the store stream");

        await Should.ThrowAsync<HttpRequestException>(async () => await page.Content.CopyToAsync(Stream.Null, Token));
    }

    [Theory]
    // The platform's cap on a raw report and on a trace.
    [InlineData(ArtifactKind.RawReport, "text/html", 256L * 1024 * 1024)]
    [InlineData(ArtifactKind.Trace, Zip, 100L * 1024 * 1024)]
    public async Task Open_TheLargestFile_IsStreamedAndNeverHeld(string kind, string mediaType, long largest)
    {
        await using var world = await StartAsync(sockets: true);
        var large = await world.SeedLargeReportAsync(largest, kind, mediaType);
        var view = await world.ViewUrlAsync(large.Id);
        var prefix = 0;
        if (kind == ArtifactKind.Trace)
        {
            view = ContentOf(view);
        }
        else
        {
            prefix = ViewerFixture.Load().Prefix.Length;
        }

        using var client = world.Client();
        var baseline = GC.GetTotalMemory(forceFullCollection: true);

        using var page = await world.OpenAsync(view, client, HttpCompletionOption.ResponseHeadersRead);
        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        await Task.Delay(TimeSpan.FromSeconds(2), Token);
        var pulledWhileStalled = world.Probe.Pulled;
        var heldWhileStalled = GC.GetTotalMemory(forceFullCollection: true) - baseline;

        var received = 0L;
        var peak = 0L;
        var buffer = new byte[64 * 1024];
        await using (var body = await page.Content.ReadAsStreamAsync(Token))
        {
            int read;
            var sinceSample = 0L;
            while ((read = await body.ReadAsync(buffer, Token)) > 0)
            {
                received += read;
                sinceSample += read;
                if (sinceSample >= 16 * 1024 * 1024)
                {
                    sinceSample = 0;
                    peak = Math.Max(peak, GC.GetTotalMemory(forceFullCollection: true) - baseline);
                }
            }
        }

        TestContext.Current.TestOutputHelper!.WriteLine(
            $"{kind} {largest} B: pulled while stalled {pulledWhileStalled} B, heap growth stalled "
            + $"{heldWhileStalled} B, peak while reading {peak} B");
        received.ShouldBe(page.Content.Headers.ContentLength!.Value);
        received.ShouldBe(largest + prefix);
        pulledWhileStalled.ShouldBeLessThan(32L * 1024 * 1024, "a client that reads nothing stops the store read");
        heldWhileStalled.ShouldBeLessThan(64L * 1024 * 1024);
        peak.ShouldBeLessThan(64L * 1024 * 1024);
    }

    private static async Task UntilAsync(Func<bool> condition, string what)
    {
        for (var attempt = 0; attempt < 300 && !condition(); attempt++)
        {
            await Task.Delay(100, Token);
        }

        condition().ShouldBeTrue(what);
    }
}
