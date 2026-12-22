using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Authoring.Application.Generation;
using Microsoft.Extensions.DependencyInjection;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

/// <summary>
/// The queue's entry into <see cref="GenerationRunJob"/>. It opens a scope per attempt because the job places its call
/// with no transaction open, which the consumer's attempt transaction must never span.
/// </summary>
internal sealed class GenerationRunTaskHandler(IServiceScopeFactory serviceScopes)
    : ITransactionlessTaskHandler<GenerationRunPayload>
{
    /// <inheritdoc />
    public string TaskType => GenerationRunTask.TaskType;

    /// <inheritdoc />
    public async ValueTask HandleAsync(GenerationRunPayload payload, Guid orgId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        await using var services = serviceScopes.CreateAsyncScope();
        await services.ServiceProvider
            .GetRequiredService<GenerationRunJob>()
            .RunAsync(payload.GenerationId, orgId, cancellationToken)
            .ConfigureAwait(false);
    }
}
