using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

/// <summary>
/// Allows one PDF render per process: PDFsharp/MigraDoc is CPU-heavy and not cancellable, so a second caller is
/// answered 429 at once rather than queueing a request thread. The lease is released on every outcome, including a
/// refusal or a cancelled request.
/// </summary>
internal static class ReportPdfRenderGate
{
    private static readonly SemaphoreSlim SingleRender = new(1, 1);

    /// <summary>Takes the gate without waiting; null when another render holds it.</summary>
    internal static IDisposable? TryEnter() => SingleRender.Wait(0) ? new RenderLease(SingleRender) : null;

    /// <summary>
    /// Runs the asynchronous PDF download under the gate: the lease is taken before the snapshot is read, parsed or
    /// mapped, so a busy refusal never loads the payload; it is released on every outcome, including cancellation.
    /// </summary>
    internal static async ValueTask<Result<IResult>> RunAsync(Func<ValueTask<Result<IResult>>> render, Func<Error> busy)
    {
        using var lease = TryEnter();
        return lease is null
            ? Result.Failure<IResult>(busy())
            : await render().ConfigureAwait(false);
    }

    private sealed class RenderLease(SemaphoreSlim gate) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                gate.Release();
            }
        }
    }
}
