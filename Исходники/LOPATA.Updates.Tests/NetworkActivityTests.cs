using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Lopata.Network;

namespace Lopata.Updates.Tests;

[TestClass]
[DoNotParallelize]
public sealed class NetworkActivityTests
{
    [TestMethod]
    public async Task ProtocolKeepsProcessIdentityAndDistinguishesUnavailableSource()
    {
        NetworkProcessIdentity[] identities = [new(554, 87654, true), new(44, 6543, false)];
        using var request = new MemoryStream(NetworkMonitorProtocol.EncodeProcesses(identities));
        var decoded = await NetworkMonitorProtocol.ReadProcessesAsync(request, CancellationToken.None);
        CollectionAssert.AreEqual(identities, decoded);

        var snapshot = new WindowsNetworkSnapshot(123, new(208, 112, 16, 15), 2, false);
        Assert.AreEqual(snapshot, NetworkMonitorProtocol.DecodeSnapshot(NetworkMonitorProtocol.EncodeSnapshot(snapshot)));
        Assert.IsNull(NetworkMonitorProtocol.DecodeSnapshot(NetworkMonitorProtocol.EncodeSnapshot(snapshot with { SourceId = 0 })));
        Assert.IsNull(NetworkMonitorProtocol.DecodeSnapshot([0, 1, 2]));
    }

    [TestMethod]
    public async Task CountsRequestAndResponseHeadersAndBodyFromTheActualSocket()
    {
        var address = NetworkInterface.GetAllNetworkInterfaces()
            .Where(item => item.OperationalStatus == OperationalStatus.Up)
            .SelectMany(item => item.GetIPProperties().UnicastAddresses)
            .Select(item => item.Address)
            .FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork && NetworkHttp.IsExternalAddress(ip));
        if (address is null) { Assert.Inconclusive("The test needs an active non-loopback IPv4 address."); return; }
        await CheckTransferAsync(address, countBytes: true);
    }

    [TestMethod]
    public Task IgnoresInProcessLoopbackTransport() => CheckTransferAsync(IPAddress.Loopback, countBytes: false);

    private static async Task CheckTransferAsync(IPAddress address, bool countBytes)
    {
        var payload = new byte[8192];
        var response = "HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"u8.ToArray();
        using var listener = new TcpListener(address, 0);
        listener.Start();
        using var until = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var client = new HttpClient(NetworkHttp.CreateHandler(new SocketsHttpHandler { UseProxy = false }));
        var before = ProcessNetworkActivity.Read();
        var uri = new UriBuilder("http", address.ToString(), port).Uri;
        var getServer = ReceiveRequestAsync(listener, 0, response, until.Token);
        using var check = await client.GetAsync(uri, until.Token);
        Assert.AreEqual(HttpStatusCode.NoContent, check.StatusCode);
        int getSize = await getServer;
        var afterGet = ProcessNetworkActivity.Read();
        Assert.AreEqual(countBytes ? getSize : 0L, afterGet.SentBytes - before.SentBytes);
        Assert.AreEqual(countBytes ? response.Length : 0L, afterGet.ReceivedBytes - before.ReceivedBytes);

        var postServer = ReceiveRequestAsync(listener, payload.Length, response, until.Token);
        using var content = new ByteArrayContent(payload);
        using var post = await client.PostAsync(uri, content, until.Token);
        Assert.AreEqual(HttpStatusCode.NoContent, post.StatusCode);
        int postSize = await postServer;
        var afterPost = ProcessNetworkActivity.Read();
        Assert.AreEqual(countBytes ? postSize : 0L, afterPost.SentBytes - afterGet.SentBytes);
        Assert.AreEqual(countBytes ? response.Length : 0L, afterPost.ReceivedBytes - afterGet.ReceivedBytes);
    }

    private static async Task<int> ReceiveRequestAsync(TcpListener listener, int bodyLength, byte[] response, CancellationToken token)
    {
        using var client = await listener.AcceptTcpClientAsync(token);
        using var stream = client.GetStream();
        var header = new StringBuilder();
        var one = new byte[1];
        while (header.Length < 4096)
        {
            await stream.ReadExactlyAsync(one, token);
            header.Append((char)one[0]);
            if (header.Length >= 4 && header[^4] == '\r' && header[^3] == '\n' && header[^2] == '\r' && header[^1] == '\n') break;
        }
        await stream.ReadExactlyAsync(new byte[bodyLength], token);
        await stream.WriteAsync(response, token);
        return header.Length + bodyLength;
    }
}
