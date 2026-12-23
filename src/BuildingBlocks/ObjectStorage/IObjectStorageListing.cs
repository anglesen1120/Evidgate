namespace Evidgate.BuildingBlocks.ObjectStorage;

/// <summary>One stored object as the store lists it.</summary>
/// <param name="Key">The object key, as stored.</param>
/// <param name="LastModified">When the store last wrote the object, by the store's own clock.</param>
public sealed record ListedObject(string Key, DateTimeOffset LastModified);

/// <summary>One page of a listing, keys in UTF-8 byte order.</summary>
/// <param name="Objects">The page's objects; empty when nothing lies after the start key.</param>
/// <param name="HasMore">True when a later page exists: list again after the last key of this one.</param>
public sealed record ObjectListPage(IReadOnlyList<ListedObject> Objects, bool HasMore);

/// <summary>
/// Enumeration of the bucket. Separate from <see cref="IObjectStorage"/> because only the background sweep may see
/// keys it was not handed, and no request path resolves this.
/// </summary>
public interface IObjectStorageListing
{
    /// <summary>
    /// One page of at most <paramref name="maxKeys"/> objects under <paramref name="prefix"/>, after
    /// <paramref name="startAfter"/>. A missing bucket or a refused call throws, never answers an empty page.
    /// </summary>
    /// <param name="prefix">A relative prefix ending in <c>/</c>.</param>
    /// <param name="startAfter">The last key already seen, or null for the first page.</param>
    /// <param name="maxKeys">1 to 1000.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<ObjectListPage> ListAsync(string prefix, string? startAfter, int maxKeys, CancellationToken cancellationToken);
}
