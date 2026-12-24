using Evidgate.BuildingBlocks.SharedKernel.Serialization;

namespace Evidgate.Modules.Notifications.Email;

/// <summary>How a bounded provider response body read ended.</summary>
internal enum BodyRead
{
    Complete,
    TooLarge,
    TimedOut,
    Unreachable,
}

/// <summary>The bytes read from a provider response, under the cap, and how the read ended.</summary>
internal readonly record struct BodyResult(byte[]? Bytes, BodyRead Status);

/// <summary>Reads a provider response body under one byte cap and one deadline, linked to the caller's token.</summary>
internal static class ProviderResponseRead
{
    internal static async ValueTask<BodyResult> ReadBoundedAsync(
        HttpResponseMessage response,
        int maxBytes,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);

        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bounded.CancelAfter(timeout);
        try
        {
            using var stream = await response.Content.ReadAsStreamAsync(bounded.Token).ConfigureAwait(false);
            var bytes = await BoundedStreamBody
                .ReadBytesAsync(stream, maxBytes, bounded.Token, response.Content.Headers.ContentLength)
                .ConfigureAwait(false);
            return new BodyResult(bytes, bytes is null ? BodyRead.TooLarge : BodyRead.Complete);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new BodyResult(null, BodyRead.TimedOut);
        }
        catch (HttpRequestException)
        {
            return new BodyResult(null, BodyRead.Unreachable);
        }
        catch (IOException)
        {
            return new BodyResult(null, BodyRead.Unreachable);
        }
    }
}
