using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

namespace Evidgate.Modules.Orchestrator.Application.Environments;

/// <summary>
/// <see cref="IScriptEnvironmentReader"/> over the caller's tenant transaction. It reads the environment pointer and
/// the pointed revision in one statement and writes nothing.
/// </summary>
/// <param name="db">The Dapper path over the ambient scope.</param>
/// <param name="scopes">The ambient tenant scope the org predicate comes from.</param>
internal sealed class ScriptEnvironmentReader(ITenantDb db, ITenantScopeAccessor scopes) : IScriptEnvironmentReader
{
    /// <inheritdoc />
    public async ValueTask<ScriptEnvironmentSnapshot?> FindCurrentAsync(
        Guid projectId,
        string environmentKey,
        CancellationToken cancellationToken)
    {
        var row = await db.QuerySingleOrDefaultAsync<EnvironmentRevisionRow>(
            ScriptEnvironmentSql.CurrentByKey,
            new { org_id = scopes.Require().OrgId, project_id = projectId, environment_key = environmentKey },
            cancellationToken).ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        return new ScriptEnvironmentSnapshot(row.Key, row.RevisionHash, ParseBaseUrls(row.BaseUrls));
    }

    /// <summary>The stored <c>base_urls</c> object as a string dictionary; a value that is not a string is skipped.</summary>
    private static Dictionary<string, string> ParseBaseUrls(string json)
    {
        var urls = new Dictionary<string, string>(StringComparer.Ordinal);
        using var document = JsonDocument.Parse(json);

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return urls;
        }

        foreach (var member in document.RootElement.EnumerateObject())
        {
            if (member.Value.ValueKind == JsonValueKind.String && member.Value.GetString() is { } value)
            {
                urls[member.Name] = value;
            }
        }

        return urls;
    }

    /// <summary>The one row of the read: the key, the revision hash and the stored base URLs as JSON text.</summary>
    private sealed class EnvironmentRevisionRow
    {
        public string Key { get; set; } = string.Empty;

        public string RevisionHash { get; set; } = string.Empty;

        public string BaseUrls { get; set; } = "{}";
    }
}
