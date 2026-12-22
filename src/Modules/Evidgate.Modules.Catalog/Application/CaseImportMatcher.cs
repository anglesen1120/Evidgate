using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Catalog.Infrastructure.Persistence;

namespace Evidgate.Modules.Catalog.Application;

/// <summary>
/// Proposes a case for pending identities by the classification report mapping uses. It writes only proposals and
/// conflicts, never a binding.
/// </summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
internal sealed class CaseImportMatcher(ITenantDb db) : ICaseImportMatcher
{
    private static readonly JsonSerializerOptions Snake = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <inheritdoc />
    public async ValueTask ProposeAsync(
        Guid projectId,
        IReadOnlyList<CaseImportCandidate> candidates,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (candidates.Count == 0)
        {
            return;
        }

        var pending = await db.QueryAsync<PendingKey>(
            CaseImportSql.UnmappedKeys,
            new { project_id = projectId },
            cancellationToken).ConfigureAwait(false);
        if (pending.Count == 0)
        {
            return;
        }

        var index = TestNameIndex.Build(candidates.Select(item => (item.CaseId.ToString("D"), item.CaseName, item.FilePath)));
        var changes = new List<Proposal>();
        foreach (var key in pending)
        {
            var matched = index.Match(key.SuiteKey, key.DisplayName);
            if (matched.Count == 0)
            {
                continue;
            }

            var proposed = matched.Count == 1 ? Guid.Parse(matched.First()) : (Guid?)null;

            // Two candidates, or a second case answering to an already proposed key, is a conflict a person settles.
            if (proposed is null || (key.ProposedCaseId is { } earlier && earlier != proposed))
            {
                changes.Add(new Proposal(key.Id, "conflicted", null));
            }
            else if (key.ProposedCaseId is null)
            {
                changes.Add(new Proposal(key.Id, "unmapped", proposed));
            }
        }

        if (changes.Count > 0)
        {
            await db.ExecuteAsync(
                CaseImportSql.ApplyProposals,
                new { rows = JsonSerializer.Serialize(changes, Snake) },
                cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed record PendingKey
    {
        public Guid Id { get; init; }

        public string SuiteKey { get; init; } = string.Empty;

        public string DisplayName { get; init; } = string.Empty;

        public Guid? ProposedCaseId { get; init; }
    }

    private sealed record Proposal(Guid Id, string State, Guid? ProposedCaseId);
}
