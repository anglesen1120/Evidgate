using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

/// <summary>
/// The validated answers of earlier runs, kept per project under their cache key. A stored answer is re-checked on
/// every read, so one that no longer passes is a miss rather than an error.
/// </summary>
internal sealed class GenerationCache(ITenantDb db, TimeProvider time)
{
    // Half the column's limit, because jsonb text is wider than a compact answer.
    private const int MaxContentBytes = 512 * 1024;

    /// <summary>The stored answer of the key, or null when none is stored or the stored one is not usable.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project the run belongs to.</param>
    /// <param name="cacheKey">The key <see cref="GenerationCacheKey.Compute"/> produced.</param>
    /// <param name="outputSchemaVersion">The schema the run expects.</param>
    /// <param name="accepts">The action's validator.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<string?> FindAsync(
        Guid orgId,
        Guid projectId,
        string cacheKey,
        string outputSchemaVersion,
        Func<string, bool> accepts,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accepts);

        var row = await db.QuerySingleOrDefaultAsync<AuthoringGenerationCacheSql.StoredRow>(
            AuthoringGenerationCacheSql.Find,
            new { org_id = orgId, project_id = projectId, cache_key = cacheKey },
            cancellationToken).ConfigureAwait(false);

        return row is not null
            && string.Equals(row.OutputSchemaVersion, outputSchemaVersion, StringComparison.Ordinal)
            && string.Equals(Digest(row.Output), row.OutputHash, StringComparison.Ordinal)
            && accepts(row.Output)
                ? row.Output
                : null;
    }

    /// <summary>
    /// Stores a validated answer under the run's own key. An answer that is too large, or that the database cannot hold
    /// as JSON, is not stored; the run that paid for it still keeps its drafts.
    /// </summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="run">The producing run.</param>
    /// <param name="settingsHash">The digest of the pinned settings.</param>
    /// <param name="profileHash">The digest of the pinned role profile.</param>
    /// <param name="content">The raw answer that passed validation.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task StoreAsync(
        Guid orgId,
        AuthoringGenerationSql.RunRow run,
        string settingsHash,
        string profileHash,
        string content,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        if (Encoding.UTF8.GetByteCount(content) > MaxContentBytes
            || !Storable(content)
            || Digest(content) is not { } digest)
        {
            return;
        }

        await db.ExecuteAsync(
            AuthoringGenerationCacheSql.Insert,
            new
            {
                id = Guid.CreateVersion7(),
                org_id = orgId,
                project_id = run.ProjectId,
                cache_key = run.CacheKey,
                action = run.Action,
                output_kind = run.OutputKind,
                output_schema_version = run.OutputSchemaVersion,
                prompt_version = run.PromptVersion,
                model = run.Model,
                input_hash = run.InputHash,
                ai_settings_content_hash = settingsHash,
                role_profile_content_hash = profileHash,
                run_note_hash = GenerationCacheKey.NoRunNoteHash,
                output = content,
                output_hash = digest,
                producer_generation_id = run.Id,
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Counts one run served from the key's stored answer.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="cacheKey">The key.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal Task CountHitAsync(Guid orgId, Guid projectId, string cacheKey, CancellationToken cancellationToken) =>
        db.ExecuteAsync(
            AuthoringGenerationCacheSql.CountHit,
            new { org_id = orgId, project_id = projectId, cache_key = cacheKey, now = time.GetUtcNow() },
            cancellationToken);

    private static string? Digest(string content)
    {
        try
        {
            return CanonicalHash.Compute(content);
        }
        catch (JsonCanonicalizationException)
        {
            return null;
        }
    }

    // jsonb refuses a NUL and an unpaired surrogate; a refused insert would abort the transaction that holds the drafts.
    private static bool Storable(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            return StorableElement(document.RootElement);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool StorableElement(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => !element.GetString()!.Contains('\0', StringComparison.Ordinal),
        JsonValueKind.Array => element.EnumerateArray().All(StorableElement),
        JsonValueKind.Object => element.EnumerateObject().All(
            member => !member.Name.Contains('\0', StringComparison.Ordinal) && StorableElement(member.Value)),
        _ => true,
    };
}
