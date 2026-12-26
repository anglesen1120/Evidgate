using System.Collections.Concurrent;
using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.Logging;

namespace Tenancy.IntegrationTests;

public sealed partial class CandidateGenerationTests
{
    /// <summary>
    /// The page outline of the failed attempt: buttons with the names <see cref="Names"/> gives for a call, after
    /// <see cref="OnRead"/> has run. It stands for the stored a11y file, which is read outside every transaction.
    /// </summary>
    private sealed class OutlineDouble : IIncidentSnapshotReader
    {
        private int _calls;

        internal int Calls => Volatile.Read(ref _calls);

        internal Func<int, string[]> Names { get; set; } = _ => ["Save orders"];

        internal Func<int, Task> OnRead { get; set; } = _ => Task.CompletedTask;

        internal bool Truncated { get; set; }

        internal IncidentSnapshotScope Scope { get; set; } = IncidentSnapshotScope.Page;

        public async Task<IncidentSnapshotRead> ReadAsync(
            Guid orgId, Guid projectId, Guid incidentId, CancellationToken cancellationToken)
        {
            var call = Interlocked.Increment(ref _calls);
            await OnRead(call);
            var nodes = Names(call)
                .Select(name => new IncidentSnapshotNode(0, "button", name, null, null, null, false, false, false))
                .ToArray();
            return new IncidentSnapshotRead(
                new IncidentSnapshotPage(Scope, Truncated, nodes), null, []);
        }
    }

    /// <summary>The objects the patch writer stored, by key.</summary>
    private sealed class PatchStorageDouble : IObjectStorageWriter
    {
        internal ConcurrentDictionary<string, byte[]> Objects { get; } = new(StringComparer.Ordinal);

        public Task PutAsync(
            string objectKey, ReadOnlyMemory<byte> bytes, string contentType, CancellationToken cancellationToken)
        {
            Objects[objectKey] = bytes.ToArray();
            return Task.CompletedTask;
        }
    }

    /// <summary>One earlier similar incident for every query, and the number of queries.</summary>
    private sealed class RetrievalDouble : IRetrievalQuery
    {
        private int _calls;

        internal Guid Earlier { get; } = Guid.CreateVersion7();

        internal int Calls => Volatile.Read(ref _calls);

        public Task<IReadOnlyList<RetrievedIncident>> FindAsync(
            Guid projectId, Guid incidentId, int k, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            IReadOnlyList<RetrievedIncident> found =
            [
                new(Earlier, Guid.Empty, Guid.Empty, null, null, "locator_not_found", null, null, null, null,
                    "chromium", null, null, DateTimeOffset.UnixEpoch, default, 0d, []),
            ];
            return Task.FromResult(found);
        }
    }

    /// <summary>Every log record's message, state pairs and exception.</summary>
    private sealed class LogDouble : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _lines = new();

        internal string[] Lines => [.. _lines];

        public ILogger CreateLogger(string categoryName) => new Sink(_lines);

        public void Dispose()
        {
        }

        private sealed class Sink(ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                lines.Enqueue(formatter(state, exception));
                if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
                {
                    foreach (var pair in pairs)
                    {
                        lines.Enqueue(pair.Key + "=" + pair.Value);
                    }
                }

                if (exception is not null)
                {
                    lines.Enqueue(exception.ToString());
                }
            }
        }
    }
}
