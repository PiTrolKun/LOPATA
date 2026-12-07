using System.Diagnostics;

namespace Lopata.Network;

public readonly record struct NetworkActivitySnapshot(long ReceivedBytes, long SentBytes, long ReceivedAt, long SentAt);

public static class ProcessNetworkActivity
{
    private static long _receivedBytes, _sentBytes, _receivedAt, _sentAt;

    public static NetworkActivitySnapshot Read() => new(
        Interlocked.Read(ref _receivedBytes), Interlocked.Read(ref _sentBytes),
        Volatile.Read(ref _receivedAt), Volatile.Read(ref _sentAt));

    public static void Received(int bytes)
    {
        if (bytes <= 0) return;
        Interlocked.Add(ref _receivedBytes, bytes);
        Volatile.Write(ref _receivedAt, Stopwatch.GetTimestamp());
    }

    public static void Sent(int bytes)
    {
        if (bytes <= 0) return;
        Interlocked.Add(ref _sentBytes, bytes);
        Volatile.Write(ref _sentAt, Stopwatch.GetTimestamp());
    }
}
