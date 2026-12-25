using System.Buffers;
using System.Text;
using Evidgate.BuildingBlocks.ObjectStorage;

namespace Evidgate.Api.Viewer;

/// <summary>
/// How a stored HTML report goes on the wire: the headers that confine it and one fixed prefix in front of the
/// stored bytes. The stored object and the download are never changed.
/// </summary>
internal static class ReportDocument
{
    private const int BufferBytes = 64 * 1024;

    /// <summary>The policy of every other answer on the content host.</summary>
    internal const string StrictPolicy = "sandbox; default-src 'none'; frame-ancestors 'none'";

    // Scripts run in an opaque origin: no allow-same-origin, so no cookie, storage or parent of any origin, and no
    // connect-src, so no request from the page. A policy does not govern WebRTC or the page navigating itself.
    private const string ReportPolicy =
        "sandbox allow-scripts; default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; "
        + "img-src data: blob:; font-src data:; media-src data: blob:; base-uri 'none'; form-action 'none'; "
        + "frame-ancestors ";

    // A sandboxed page throws on any access to web storage, and the Playwright report reads it while starting. The
    // script puts an in-memory stand-in that dies with the page. The doctype keeps the document out of quirks mode.
    private static readonly byte[] Prefix = Encoding.UTF8.GetBytes(
        "<!DOCTYPE html><script>for(const k of['localStorage','sessionStorage']){try{void window[k]}catch{"
        + "const m=new Map();Object.defineProperty(window,k,{configurable:true,value:{get length(){return m.size},"
        + "key:i=>[...m.keys()][i]??null,getItem:n=>m.get(String(n))??null,"
        + "setItem:(n,v)=>{m.set(String(n),String(v))},removeItem:n=>{m.delete(String(n))},"
        + "clear:()=>m.clear()}})}}</script>");

    /// <summary>
    /// Writes the report, or returns false without writing anything when the bytes are UTF-16: the prefix would
    /// garble them, so such a file is not served as a page.
    /// </summary>
    internal static async Task<bool> WriteAsync(
        HttpResponse response,
        ObjectReadHandle content,
        string appSource,
        CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferBytes);
        try
        {
            var read = await content.Content
                .ReadAtLeastAsync(buffer, 2, throwOnEndOfStream: false, cancellationToken)
                .ConfigureAwait(false);
            if (read >= 2 && buffer[0] + buffer[1] == 0xFF + 0xFE && buffer[0] >= 0xFE)
            {
                return false;
            }

            SetHeaders(response, appSource, Prefix.Length + content.Length);
            await response.Body.WriteAsync(Prefix, cancellationToken).ConfigureAwait(false);
            while (read > 0)
            {
                await response.Body.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                read = await content.Content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            }

            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void SetHeaders(HttpResponse response, string appSource, long length)
    {
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "text/html; charset=utf-8";
        response.ContentLength = length;

        var headers = response.Headers;
        headers.ContentSecurityPolicy = ReportPolicy + appSource;
        headers.AcceptRanges = "none";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        // No opener policy: the HTML standard makes one on a sandboxed top-level answer a network error.
    }
}
