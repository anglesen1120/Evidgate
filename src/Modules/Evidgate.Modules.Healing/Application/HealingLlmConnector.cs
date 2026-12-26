using System.Net;
using System.Net.Sockets;
using Evidgate.BuildingBlocks.SharedKernel.Security;

namespace Evidgate.Modules.Healing.Application;

/// <summary>Resolves a host name to the addresses a connection to it may use.</summary>
/// <param name="host">The host the connection is for.</param>
/// <param name="cancellationToken">Cancels the lookup.</param>
internal delegate ValueTask<IPAddress[]> HealingHostResolver(string host, CancellationToken cancellationToken);

/// <summary>
/// The provider's outbound connection. The base-address check only sees the name a request carries, so the connection
/// itself resolves the host once, refuses it when any answer is outside public space, and connects to exactly the
/// addresses it judged: a public name that resolves to an internal address, or one that changes its answer between a
/// check and a connect, cannot reach the platform network.
/// </summary>
internal static class HealingLlmConnector
{
    // States the refusal without the address, the host or the URL: none of them may reach a log.
    private const string Refusal = "the provider host does not resolve to a public address, so no connection was made";

    /// <summary>The system resolver the module uses when a composition injects none.</summary>
    internal static HealingHostResolver SystemResolver { get; } =
        (host, cancellationToken) => new ValueTask<IPAddress[]>(Dns.GetHostAddressesAsync(host, cancellationToken));

    /// <summary>
    /// The primary handler of the provider's client: no redirect (it would leave the configured endpoint), no proxy (a
    /// proxy would resolve and connect on its own), no trace headers (they would carry this platform's identifiers to
    /// a third party), and, when <paramref name="pinPublicAddresses"/> is set, a connection that goes only to checked
    /// public addresses.
    /// </summary>
    /// <param name="pinPublicAddresses">False only in Development, where the provider may be a local stub.</param>
    /// <param name="resolver">The name resolution the connection judges.</param>
    internal static SocketsHttpHandler CreateHandler(bool pinPublicAddresses, HealingHostResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);

        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ActivityHeadersPropagator = null,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };

        if (pinPublicAddresses)
        {
            handler.ConnectCallback = (context, cancellationToken) => ConnectAsync(context, resolver, cancellationToken);
        }

        return handler;
    }

    private static async ValueTask<Stream> ConnectAsync(
        SocketsHttpConnectionContext context,
        HealingHostResolver resolver,
        CancellationToken cancellationToken)
    {
        var endpoint = context.DnsEndPoint;
        var addresses = await resolver(endpoint.Host, cancellationToken).ConfigureAwait(false);

        // One bad answer refuses the whole connection: the socket would otherwise be free to fall through to it.
        if (addresses.Length == 0 || Array.Exists(addresses, PublicNetworkAddress.IsBlocked))
        {
            throw new HealingLlmNotSentException(Refusal);
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, endpoint.Port, cancellationToken).ConfigureAwait(false);

            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
