namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>One live site a project lets the hosted runner reach.</summary>
/// <param name="Id">The origin's id, used to remove it.</param>
/// <param name="Origin">The canonical writing: lower-case punycode host, port omitted when it is 443.</param>
/// <param name="CreatedAt">When the origin was declared.</param>
public sealed record HostedOriginDto(Guid Id, string Origin, DateTimeOffset CreatedAt);

/// <summary>The live hosted origins of one project, oldest first; at most <c>HostedOrigin.MaxPerProject</c>.</summary>
/// <param name="Items">The origins.</param>
public sealed record HostedOriginListDto(IReadOnlyList<HostedOriginDto> Items);
