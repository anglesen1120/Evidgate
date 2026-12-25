using Evidgate.BuildingBlocks.ObjectStorage;

namespace Evidgate.Modules.Evidence.Application;

/// <summary>The one bounded object fetch the cross-module readers share.</summary>
internal static class BoundedObjectRead
{
    /// <summary>The largest read <see cref="IObjectStorage.GetAsync"/> accepts.</summary>
    private const long StorageReadLimit = 268_435_456;

    /// <summary>
    /// The object's bytes, or null when it is absent or the store refused the read.
    /// </summary>
    /// <param name="storage">The object store.</param>
    /// <param name="objectKey">The server-minted key.</param>
    /// <param name="maxBytes">The most bytes accepted.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="InvalidOperationException">The object is longer than <paramref name="maxBytes"/>.</exception>
    public static async Task<byte[]?> FetchAsync(
        IObjectStorage storage,
        string objectKey,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        // Clamped into the store's accepted range: a cap of zero or below is a refusal the caller already made, and a
        // cap above the store's own ceiling would otherwise throw an argument error instead of a bounded read.
        try
        {
            return await storage
                .GetAsync(objectKey, Math.Clamp(maxBytes, 1, StorageReadLimit), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ObjectStorageException)
        {
            // A store that refuses the read is "no bytes" to the caller, never a retry against a store that is down;
            // the artifact itself is left as it is.
            return null;
        }
    }
}
