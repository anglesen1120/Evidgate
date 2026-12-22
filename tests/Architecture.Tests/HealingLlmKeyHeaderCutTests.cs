using Evidgate.Modules.Healing.Application;
using Shouldly;
using Xunit;

namespace Architecture.Tests;

/// <summary>A window cut is accepted only when every part's key headers were actually counted.</summary>
public sealed class HealingLlmKeyHeaderCutTests
{
    [Theory]
    [InlineData(1, int.MaxValue, 0)]
    [InlineData(1, 0, int.MaxValue)]
    [InlineData(0, int.MaxValue, 0)]
    [InlineData(int.MaxValue, 1, 0)]
    public void A_count_that_timed_out_refuses_the_cut(int joined, int left, int right) =>
        RedactionRules.KeyHeadersParted(joined, left, right).ShouldBeTrue();

    [Theory]
    [InlineData(0, 0, 0, false)]
    [InlineData(1, 1, 0, false)]
    [InlineData(2, 1, 1, false)]
    [InlineData(1, 0, 0, true)]
    public void Counted_headers_refuse_the_cut_only_when_it_parts_one(int joined, int left, int right, bool parted) =>
        RedactionRules.KeyHeadersParted(joined, left, right).ShouldBe(parted);
}
