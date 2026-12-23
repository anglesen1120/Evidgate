using System.Net;
using Evidgate.BuildingBlocks.ObjectStorage;

namespace Tenancy.IntegrationTests;

/// <summary>What the storage decorator does to the next delete or head.</summary>
public enum RetentionFault
{
    /// <summary>Every call goes through.</summary>
    None,

    /// <summary>The delete throws before it reaches the store: the worker died after the row was marked.</summary>
    CrashBeforeDelete,

    /// <summary>The delete reaches the store, then the answer is lost: the object is gone, the caller sees a failure.</summary>
    DeleteThenFail,

    /// <summary>The store refuses the delete and the object stays.</summary>
    RefuseDelete,

    /// <summary>The delete answers success and removes nothing, so the follow-up head still finds the object.</summary>
    IgnoreDelete,

    /// <summary>The head fails, which is not an answer that the object is gone.</summary>
    FailHead,

    /// <summary>The head passes until a delete has been attempted, then fails: the delete is accepted but unverifiable.</summary>
    FailHeadAfterDelete,
}

/// <summary>
/// The real object store with a fault switch and a call counter. Every call first runs <c>beforeCall</c>, which is where
/// a test asserts that no tenant scope and no database transaction is open at that moment.
/// </summary>
internal sealed class RetentionFaultStorage(IObjectStorage inner, Func<Task>? beforeCall = null) : IObjectStorage
{
    /// <summary>The fault applied to the next calls; <see cref="RetentionFault.None"/> passes them through.</summary>
    public RetentionFault Fault { get; set; }

    /// <summary>Keys whose delete the store refuses, whatever <see cref="Fault"/> says.</summary>
    public Func<string, bool>? RefusesDelete { get; init; }

    /// <summary>Calls of any kind that reached this seam.</summary>
    public int Total { get; private set; }

    /// <summary>Delete calls that reached this seam.</summary>
    public int Deletes { get; private set; }

    /// <summary>Head calls that reached this seam.</summary>
    public int Heads { get; private set; }

    public PresignedPut PresignPut(PresignPutRequest request)
    {
        Total++;
        return inner.PresignPut(request);
    }

    public PresignedGet PresignGet(string objectKey)
    {
        Total++;
        return inner.PresignGet(objectKey);
    }

    public async Task<ObjectHead?> HeadAsync(string objectKey, CancellationToken cancellationToken)
    {
        await EnterAsync();
        Heads++;
        if (Fault == RetentionFault.FailHead
            || (Fault == RetentionFault.FailHeadAfterDelete && Deletes > 0))
        {
            throw new ObjectStorageException("head", "InternalError", HttpStatusCode.InternalServerError);
        }

        return await inner.HeadAsync(objectKey, cancellationToken);
    }

    public async Task<byte[]?> ReadPrefixAsync(
        string objectKey,
        int maxBytes,
        CancellationToken cancellationToken,
        string? ifMatch = null)
    {
        await EnterAsync();
        return await inner.ReadPrefixAsync(objectKey, maxBytes, cancellationToken, ifMatch);
    }

    public async Task<byte[]?> GetAsync(string objectKey, long maxBytes, CancellationToken cancellationToken)
    {
        await EnterAsync();
        return await inner.GetAsync(objectKey, maxBytes, cancellationToken);
    }

    public async Task CopyAsync(string sourceKey, string destinationKey, CancellationToken cancellationToken)
    {
        await EnterAsync();
        await inner.CopyAsync(sourceKey, destinationKey, cancellationToken);
    }

    public async Task DeleteAsync(string objectKey, CancellationToken cancellationToken)
    {
        await EnterAsync();
        Deletes++;
        if (RefusesDelete?.Invoke(objectKey) == true)
        {
            throw new ObjectStorageException("delete", "AccessDenied", HttpStatusCode.Forbidden);
        }

        switch (Fault)
        {
            case RetentionFault.CrashBeforeDelete:
                throw new InvalidOperationException("the worker stopped after the row was marked");
            case RetentionFault.RefuseDelete:
                throw new ObjectStorageException("delete", "InternalError", HttpStatusCode.InternalServerError);
            case RetentionFault.IgnoreDelete:
                return;
        }

        await inner.DeleteAsync(objectKey, cancellationToken);
        if (Fault == RetentionFault.DeleteThenFail)
        {
            throw new ObjectStorageException("delete", "SlowDown", HttpStatusCode.ServiceUnavailable);
        }
    }

    private async Task EnterAsync()
    {
        Total++;
        if (beforeCall is not null)
        {
            await beforeCall();
        }
    }
}
