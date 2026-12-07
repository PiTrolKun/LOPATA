using System.Net;
using System.Net.Sockets;

namespace Lopata.Network;

public static class NetworkHttp
{
    public static SocketsHttpHandler CreateHandler(SocketsHttpHandler? handler = null)
    {
        handler ??= new SocketsHttpHandler();
        if (handler.ConnectCallback is not null)
            throw new ArgumentException("The handler already has a connection callback.", nameof(handler));

        handler.ConnectCallback = ConnectAsync;
        return handler;
    }

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(context.DnsEndPoint, token).ConfigureAwait(false);
            var remote = (IPEndPoint)socket.RemoteEndPoint!;
            return IsExternalAddress(remote.Address)
                ? new MeasuredNetworkStream(socket)
                : new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public static bool IsExternalAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return !IPAddress.IsLoopback(address) && !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any);
    }
}
