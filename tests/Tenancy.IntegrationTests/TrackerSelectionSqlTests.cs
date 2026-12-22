using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The stored-query check that keeps a scan with its own sort order from marking items removed.</summary>
public sealed class TrackerSelectionSqlTests
{
    [Theory]
    [InlineData("project = EVG ORDER BY updated ASC")]
    [InlineData("project = EVG order   by created")]
    [InlineData("project = EVG\nORDER\n\tBY priority DESC")]
    [InlineData("ORDER BY updated DESC")]
    public void HasOwnOrderBy_UnquotedClause_IsDetected(string query) =>
        TrackerSelectionSql.HasOwnOrderBy(query).ShouldBeTrue();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("project = EVG")]
    [InlineData("project = EVG AND status = Reorder Bye")]
    [InlineData("project = EVG ORDERING BY priority")]
    [InlineData("project = EVG ORDER BY_ME")]
    [InlineData("project = EVG AND summary ~ 'order by updated'")]
    [InlineData("project = EVG AND \"order by\" = 'x'")]
    [InlineData("project = EVG AND summary ~ 'it\\'s order by now'")]
    [InlineData("project = EVG AND summary ~ 'order'' by'")]
    public void HasOwnOrderBy_QuotedOrAbsent_IsRefused(string? query) =>
        TrackerSelectionSql.HasOwnOrderBy(query).ShouldBeFalse();
}
