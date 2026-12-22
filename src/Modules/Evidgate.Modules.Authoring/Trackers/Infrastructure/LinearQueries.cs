using Evidgate.Modules.Authoring.Trackers.Application;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>
/// The only GraphQL text the Linear source ever sends. The query strings are constants; every caller choice (team,
/// project, cycle, cursor) travels in the <c>variables</c> object, so nothing a user typed is ever parsed as GraphQL.
/// </summary>
internal static class LinearQueries
{
    /// <summary>The page size of both queries.</summary>
    internal const int PageSize = 50;

    /// <summary>The teams the token can read.</summary>
    internal const string Teams =
        "query Teams($after: String) { teams(first: 50, after: $after) { nodes { id name } pageInfo { hasNextPage endCursor } } }";

    // Acceptance-criteria sub-issues are selected by label inside the query text (a constant, not caller input), so a
    // story with many unrelated sub-issues does not crowd them out of the 50 that are read.
    /// <summary>One page of issues for the <c>$filter</c> variable, with labels, parent and acceptance-criteria sub-issues.</summary>
    internal const string Issues =
        "query Issues($after: String, $filter: IssueFilter) { issues(first: 50, after: $after, filter: $filter, orderBy: createdAt) { "
        + "nodes { id identifier title description url state { type } parent { id } labels(first: 50) { nodes { name } } "
        + "children(first: 50, filter: { labels: { or: [{ name: { eqIgnoreCase: \"acceptance criteria\" } }, { name: { eqIgnoreCase: \"ac\" } }] } }) "
        + "{ nodes { id title description } } } pageInfo { hasNextPage endCursor } } }";

    /// <summary>The <c>$filter</c> variable: the team, and the project and cycle when the caller chose them.</summary>
    /// <param name="filter">The caller's choice; <see cref="TrackerImportFilter.ResourceId"/> is already validated as offered.</param>
    internal static Dictionary<string, object> IssueFilter(TrackerImportFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);

        var result = new Dictionary<string, object> { ["team"] = IdEquals(filter.ResourceId) };
        if (!string.IsNullOrWhiteSpace(filter.ProjectRef))
        {
            result["project"] = IdEquals(filter.ProjectRef);
        }

        if (!string.IsNullOrWhiteSpace(filter.CycleRef))
        {
            result["cycle"] = IdEquals(filter.CycleRef);
        }

        return result;
    }

    private static Dictionary<string, object> IdEquals(string id) =>
        new() { ["id"] = new Dictionary<string, string> { ["eq"] = id } };
}
