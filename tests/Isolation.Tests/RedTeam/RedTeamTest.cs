using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>
/// The base of every red-team test class: a test that leaves a row of the victim org changed fails.
/// </summary>
[Trait("Category", "Docker")]
public abstract class RedTeamTest(RedTeamFixture red) : IAsyncLifetime
{
    /// <summary>The world under attack.</summary>
    protected RedTeamFixture Red { get; } = red;

    /// <inheritdoc />
    public virtual ValueTask InitializeAsync() => ValueTask.CompletedTask;

    /// <inheritdoc />
    public virtual async ValueTask DisposeAsync()
    {
        var before = Red.VictimSnapshot;
        var after = await Red.SnapshotVictimAsync().ConfigureAwait(false);

        // Rebased first, so only the test that wrote fails and not every one after it.
        Red.VictimSnapshot = after;
        GC.SuppressFinalize(this);
        after.Split('\n').Except(before.Split('\n'))
            .ShouldBeEmpty("a probe changed rows of the victim org (table:rows:md5)");
    }
}
