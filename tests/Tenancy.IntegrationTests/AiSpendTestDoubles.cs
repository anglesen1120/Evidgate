using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Npgsql;

namespace Tenancy.IntegrationTests;

/// <summary>A clock the reaper reads: moved forward by a case so a fresh hold is stale without backdating rows.</summary>
internal sealed class AiSpendClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Opens the sweep role through the superuser session, standing in for the worker's sweep DSN.</summary>
internal sealed class AiSpendSweepRoleSource(PostgresTenancyFixture fixture, string database) : IWorkerSchedDataSource
{
    public async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken = default)
    {
        var connection = await fixture.OpenSuperuserAsync(database).ConfigureAwait(false);
        await using var command = new NpgsqlCommand("set role evidgate_worker_sched", connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }
}

/// <summary>Records every alert the gateway delivers; can be told to throw on the spend alert.</summary>
internal sealed class RecordingAlertSink : ITaskAlertSink
{
    private readonly ConcurrentQueue<SpendThresholdAlert> _alerts = new();
    private int _spendCalls;
    private int _providerAccountCalls;

    internal bool ThrowOnSpend { get; set; }

    internal IReadOnlyCollection<SpendThresholdAlert> Alerts => _alerts.ToArray();

    internal int SpendCalls => Volatile.Read(ref _spendCalls);

    internal int ProviderAccountCalls => Volatile.Read(ref _providerAccountCalls);

    public ValueTask NotifyAsync(ProviderAccountAlert alert, CancellationToken cancellationToken = default)
    {
        _ = Interlocked.Increment(ref _providerAccountCalls);
        return ValueTask.CompletedTask;
    }

    public ValueTask NotifyAsync(TaskDeadLetterAlert alert, CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;

    public ValueTask NotifyAsync(SpendThresholdAlert alert, CancellationToken cancellationToken = default)
    {
        _ = Interlocked.Increment(ref _spendCalls);
        _alerts.Enqueue(alert);
        if (ThrowOnSpend)
        {
            throw new InvalidOperationException("the alert sink is down");
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>A provider that blocks every call on a gate until the case releases it, counting what reached it.</summary>
internal sealed class GateProvider : IHealingLlmProvider
{
    private readonly TaskCompletionSource<bool> _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _entered;

    internal int Entered => Volatile.Read(ref _entered);

    internal HealingLlmResult Answer { get; set; } =
        new(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m);

    internal Exception? Failure { get; set; }

    public async Task<HealingLlmResult> InvokeAsync(HealingLlmRequest request, CancellationToken cancellationToken)
    {
        _ = Interlocked.Increment(ref _entered);
        await _gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (Failure is not null)
        {
            throw Failure;
        }

        return Answer;
    }

    internal void Release() => _gate.TrySetResult(true);
}

/// <summary>A provider that runs a case's delegate per attempt and counts the attempts that reached it.</summary>
internal sealed class DelegateProvider(Func<HealingLlmRequest, int, CancellationToken, Task<HealingLlmResult>> handler)
    : IHealingLlmProvider
{
    private int _calls;

    internal int Calls => Volatile.Read(ref _calls);

    public Task<HealingLlmResult> InvokeAsync(HealingLlmRequest request, CancellationToken cancellationToken)
    {
        var index = Interlocked.Increment(ref _calls);
        return handler(request, index, cancellationToken);
    }
}

/// <summary>Stands in for the provider's HTTP endpoint: counts requests and records the key presented.</summary>
internal sealed class ScriptedHttpHandler(
    Func<HttpRequestMessage, int, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    private readonly ConcurrentQueue<string?> _authorizations = new();
    private int _calls;

    internal int Calls => Volatile.Read(ref _calls);

    internal IReadOnlyList<string?> Authorizations => _authorizations.ToArray();

    internal static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var index = Interlocked.Increment(ref _calls);
        _authorizations.Enqueue(request.Headers.TryGetValues("x-api-key", out var keys)
            ? keys.Single()
            : request.Headers.Authorization?.Parameter);
        return respond(request, index, cancellationToken);
    }
}

/// <summary>A secret store a case can change between calls, or make throw with the canary in its message.</summary>
internal sealed class TestSecretStore(string? value = null, bool throws = false) : ISecretProvider
{
    public string? Value { get; set; } = value;

    public bool Throws { get; set; } = throws;

    public ValueTask<string?> GetSecretAsync(string name, CancellationToken cancellationToken = default)
    {
        if (Throws)
        {
            throw new InvalidOperationException($"the secret store could not read {name}: {Value}");
        }

        return ValueTask.FromResult(Value);
    }
}
