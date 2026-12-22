using Evidgate.Modules.Authoring.Trackers.Application;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The continuation codec: it round-trips waiting children, stays inside the bound and refuses a forged shape.</summary>
public sealed class TrackerImportCursorTests
{
    [Fact]
    public void TryWrite_WaitingChildren_RoundTripsThroughTryRead()
    {
        PendingParent[] pending = [new("S1", "E1"), new("S2", "E1")];

        TrackerImportCursor.TryWrite("abc+/=", pending, out var continuation).ShouldBeTrue();

        TrackerImportCursor.TryRead(continuation, out var read).ShouldBeTrue();
        read.ProviderCursor.ShouldBe("abc+/=");
        read.Pending.ShouldBe(pending);
    }

    [Fact]
    public void TryWrite_NothingWaiting_HandsOutTheProviderCursorUnchanged()
    {
        TrackerImportCursor.TryWrite("c2", [], out var continuation).ShouldBeTrue();

        continuation.ShouldBe("c2");
    }

    [Theory]
    [InlineData("S 1", "E1", "c2")]
    [InlineData("S1", "E:1", "c2")]
    [InlineData("S1", "E1", "c|2")]
    public void TryWrite_ValueThatWouldBreakTheShape_RefusesTheWholeContinuation(string child, string parent, string providerCursor)
    {
        TrackerImportCursor.TryWrite(providerCursor, [new PendingParent(child, parent)], out var continuation).ShouldBeFalse();

        continuation.ShouldBeNull();
    }

    [Theory]
    [InlineData("~1|c2|S1")]
    [InlineData("~1|c2|S1:E1:x")]
    [InlineData("~1|c2|S1:E1|S1:E2")]
    [InlineData("~1|c 2|S1:E1")]
    [InlineData("~1|c2|S 1:E1")]
    [InlineData("~1|c2|:E1")]
    public void TryRead_ForgedContinuation_IsRefused(string value)
    {
        TrackerImportCursor.TryRead(value, out _).ShouldBeFalse();
    }
}
