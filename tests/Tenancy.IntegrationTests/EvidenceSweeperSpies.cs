// The seams the sweeper tests put around the real store and the real queue writer: the storage spy records every call,
// asserts that no tenant scope is open during one, injects faults, and lets a test control what a listing reports (the
// store's own clock cannot be moved), and the writer records the continuation task instead of inserting it.
using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Npgsql;
using Shouldly;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Wraps the host's real <see cref="IObjectStorage"/> and <see cref="IObjectStorageListing"/>. Every storage call is
/// recorded, and one made while a tenant scope is open is kept as a violation, so a handler that holds a transaction
/// across a store call fails a test instead of passing unnoticed.
/// </summary>
internal sealed class EvidenceSweeperStorageSpy(
    IObjectStorage inner,
    IObjectStorageListing listing,
    ITenantScopeAccessor accessor) : IObjectStorage, IObjectStorageListing
{
    /// <summary>Every call in order, as the operation name and the key or prefix it named.</summary>
    public List<(string Op, string Key)> Calls { get; } = [];

    /// <summary>The operations that ran while a tenant scope was open.</summary>
    public List<string> ScopeViolations { get; } = [];

    /// <summary>Answers an exception to throw for the operation and key, or null to let the call through.</summary>
    public Func<string, string, Exception?>? Fault { get; set; }

    /// <summary>Keys whose delete takes effect and whose answer never arrives.</summary>
    public Func<string, bool>? LosesDeleteAnswer { get; set; }

    /// <summary>Replaces <see cref="ListedObject.LastModified"/> of every real listed object.</summary>
    public Func<ListedObject, DateTimeOffset>? LastModified { get; set; }

    /// <summary>Objects a hostile store adds to the first page of every <c>org/</c> listing.</summary>
    public List<ListedObject> Injected { get; } = [];

    /// <summary>Replaces the listing altogether: prefix, start key and page size in, page out.</summary>
    public Func<string, string?, int, ObjectListPage>? ListOverride { get; set; }

    public int Count(string op) => Calls.Count(call => call.Op == op);

    public IEnumerable<string> KeysOf(string op) => Calls.Where(call => call.Op == op).Select(call => call.Key);

    public PresignedPut PresignPut(PresignPutRequest request) => inner.PresignPut(request);

    public PresignedGet PresignGet(string objectKey) => inner.PresignGet(objectKey);

    public Task<ObjectHead?> HeadAsync(string objectKey, CancellationToken cancellationToken)
    {
        Enter("head", objectKey);
        return inner.HeadAsync(objectKey, cancellationToken);
    }

    public Task<byte[]?> ReadPrefixAsync(
        string objectKey,
        int maxBytes,
        CancellationToken cancellationToken,
        string? ifMatch = null)
    {
        Enter("read_prefix", objectKey);
        return inner.ReadPrefixAsync(objectKey, maxBytes, cancellationToken, ifMatch);
    }

    public Task<byte[]?> GetAsync(string objectKey, long maxBytes, CancellationToken cancellationToken)
    {
        Enter("get", objectKey);
        return inner.GetAsync(objectKey, maxBytes, cancellationToken);
    }

    public Task CopyAsync(string sourceKey, string destinationKey, CancellationToken cancellationToken)
    {
        Enter("copy", sourceKey);
        return inner.CopyAsync(sourceKey, destinationKey, cancellationToken);
    }

    public async Task DeleteAsync(string objectKey, CancellationToken cancellationToken)
    {
        Enter("delete", objectKey);
        await inner.DeleteAsync(objectKey, cancellationToken);
        if (LosesDeleteAnswer?.Invoke(objectKey) == true)
        {
            throw Refusal("delete");
        }
    }

    public async Task<ObjectListPage> ListAsync(
        string prefix,
        string? startAfter,
        int maxKeys,
        CancellationToken cancellationToken)
    {
        Enter("list", prefix);
        var page = ListOverride is { } scripted
            ? scripted(prefix, startAfter, maxKeys)
            : await listing.ListAsync(prefix, startAfter, maxKeys, cancellationToken);
        var objects = page.Objects
            .Select(listed => LastModified is { } age ? listed with { LastModified = age(listed) } : listed)
            .ToList();
        if (ListOverride is null && startAfter is null && prefix.StartsWith("org/", StringComparison.Ordinal))
        {
            objects.AddRange(Injected);
        }

        return new ObjectListPage(objects, page.HasMore);
    }

    private void Enter(string op, string key)
    {
        Calls.Add((op, key));
        if (accessor.Current is not null)
        {
            ScopeViolations.Add(op);
        }

        if (Fault?.Invoke(op, key) is { } fault)
        {
            throw fault;
        }
    }

    /// <summary>The refusal a real store gives for an operation; its message carries no key and no URL.</summary>
    public static ObjectStorageException Refusal(string op) =>
        new(op, "InternalError", System.Net.HttpStatusCode.InternalServerError);
}

/// <summary>Records the continuation task the sweeper enqueues, in place of the queue table.</summary>
internal sealed class EvidenceSweeperTaskRecorder : ITaskQueueWriter
{
    public List<TaskEnqueue> Enqueued { get; } = [];

    public Task<Guid?> EnqueueAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        TaskEnqueue task,
        CancellationToken cancellationToken = default) =>
        EnqueueAsync(task, cancellationToken);

    public Task<Guid?> EnqueueAsync(TaskEnqueue task, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        Enqueued.Add(task);
        return Task.FromResult<Guid?>(Guid.CreateVersion7());
    }

    public TaskEnqueue Single()
    {
        Enqueued.ShouldHaveSingleItem();
        return Enqueued[0];
    }
}
