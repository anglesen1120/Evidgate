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

    /// <summary>Runs one render under the gate, or returns the busy answer the caller provides.</summary>
    internal static Result<IResult> Run(Func<Result<IResult>> render, Func<Error> busy)
    {
        var lease = TryEnter();
        if (lease is null)
        {
            return Result.Failure<IResult>(busy());
        }

        using (lease)
        {
            return render();
        }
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
