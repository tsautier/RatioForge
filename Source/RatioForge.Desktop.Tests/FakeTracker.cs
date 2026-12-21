namespace RatioForge.Desktop.Tests;

using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

/// <summary>One announce as decoded by the tracker from the bytes it received.</summary>
public sealed record ReceivedAnnounce(
    string Event,
    string InfoHash,
    string PeerId,
    int Port,
    long Uploaded,
    long Downloaded,
    long Left,
    int NumWant);

/// <summary>How the fake tracker answers one announce.</summary>
public sealed record TrackerReply(string? Failure = null, bool Silent = false, int Interval = 900, int Seeders = 4, int Leechers = 2)
{
    public static readonly TrackerReply Accept = new();
}

/// <summary>Loopback tracker that records announces and answers them with a caller-supplied policy.</summary>
public abstract class FakeTracker : IDisposable
{
    private readonly ConcurrentQueue<ReceivedAnnounce> announces = new();

    public Func<ReceivedAnnounce, TrackerReply> Policy { get; set; } = _ => TrackerReply.Accept;

    public abstract string AnnounceUrl { get; }

    public ReceivedAnnounce[] Announces => announces.ToArray();

    public string[] Events => announces.Select(announce => announce.Event).ToArray();

    protected CancellationTokenSource Stopping { get; } = new();

    public virtual void Dispose()
    {
        Stopping.Cancel();
        GC.SuppressFinalize(this);
    }

    protected TrackerReply Receive(ReceivedAnnounce announce)
    {
        TrackerReply reply = Policy(announce);
        announces.Enqueue(announce);
        return reply;
    }
}

/// <summary>HTTP tracker (BEP 3) serving each connection independently.</summary>
public sealed class FakeHttpTracker : FakeTracker
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);

    public FakeHttpTracker()
    {
        listener.Start();
        AnnounceUrl = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/announce";
        _ = AcceptAsync();
    }

    public override string AnnounceUrl { get; }

    public override void Dispose()
    {
        base.Dispose();
        listener.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (!Stopping.IsCancellationRequested)
        {
            TcpClient connection = await listener.AcceptTcpClientAsync(Stopping.Token).ConfigureAwait(false);
            _ = ServeAsync(connection);
        }
    }

    private async Task ServeAsync(TcpClient connection)
    {
        using (connection)
        {
            await using NetworkStream stream = connection.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            string requestLine = await reader.ReadLineAsync(Stopping.Token).ConfigureAwait(false) ?? string.Empty;
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync(Stopping.Token).ConfigureAwait(false)))
            {
                // Discard request headers.
            }

            TrackerReply reply = Receive(Parse(requestLine));
            if (reply.Silent)
            {
                await Task.Delay(Timeout.Infinite, Stopping.Token).ConfigureAwait(false);
            }

            string body = reply.Failure is string failure
                ? $"d14:failure reason{failure.Length}:{failure}e"
                : $"d8:completei{reply.Seeders}e10:incompletei{reply.Leechers}e8:intervali{reply.Interval}e5:peers0:e";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"), Stopping.Token).ConfigureAwait(false);
        }
    }

    private static ReceivedAnnounce Parse(string requestLine)
    {
        string target = requestLine.Split(' ')[1];
        Dictionary<string, string> query = target[(target.IndexOf('?') + 1)..].Split('&')
            .Select(part => part.Split('=', 2))
            .ToDictionary(part => part[0], part => part.Length > 1 ? part[1] : string.Empty);
        long Number(string key) => long.Parse(query[key], CultureInfo.InvariantCulture);
        return new ReceivedAnnounce(
            query.GetValueOrDefault("event", "update"),
            Convert.ToHexString(PercentDecode(query["info_hash"])).ToLowerInvariant(),
            Convert.ToHexString(PercentDecode(query["peer_id"])),
            (int)Number("port"),
            Number("uploaded"),
            Number("downloaded"),
            Number("left"),
            (int)Number("numwant"));
    }

    private static byte[] PercentDecode(string value)
    {
        var bytes = new List<byte>();
        for (int index = 0; index < value.Length; index++)
        {
            if (value[index] == '%')
            {
                bytes.Add(Convert.ToByte(value.Substring(index + 1, 2), 16));
                index += 2;
            }
            else
            {
                bytes.Add((byte)value[index]);
            }
        }

        return bytes.ToArray();
    }
}

/// <summary>UDP tracker (BEP 15) that checks the connection handshake before accepting an announce.</summary>
public sealed class FakeUdpTracker : FakeTracker
{
    private const long ProtocolId = 0x41727101980;
    private const long ConnectionId = 0x1122334455667788;
    private readonly UdpClient server = new(new IPEndPoint(IPAddress.Loopback, 0));

    public FakeUdpTracker()
    {
        AnnounceUrl = $"udp://127.0.0.1:{((IPEndPoint)server.Client.LocalEndPoint!).Port}/announce";
        _ = ServeAsync();
    }

    public override string AnnounceUrl { get; }

    public override void Dispose()
    {
        base.Dispose();
        server.Dispose();
    }

    private async Task ServeAsync()
    {
        while (!Stopping.IsCancellationRequested)
        {
            UdpReceiveResult packet = await server.ReceiveAsync(Stopping.Token).ConfigureAwait(false);
            byte[]? response = Respond(packet.Buffer);
            if (response is not null)
            {
                await server.SendAsync(response, packet.RemoteEndPoint, Stopping.Token).ConfigureAwait(false);
            }
        }
    }

    private byte[]? Respond(byte[] request)
    {
        long connection = BinaryPrimitives.ReadInt64BigEndian(request);
        int action = BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(8));
        ReadOnlySpan<byte> transaction = request.AsSpan(12, 4);
        if (action == 0 && connection == ProtocolId)
        {
            var connect = new byte[16];
            transaction.CopyTo(connect.AsSpan(4));
            BinaryPrimitives.WriteInt64BigEndian(connect.AsSpan(8), ConnectionId);
            return connect;
        }

        if (action != 1 || connection != ConnectionId || request.Length != 98)
        {
            return null;
        }

        TrackerReply reply = Receive(new ReceivedAnnounce(
            BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(80)) switch
            {
                1 => "completed",
                2 => "started",
                3 => "stopped",
                _ => "update",
            },
            Convert.ToHexString(request, 16, 20).ToLowerInvariant(),
            Convert.ToHexString(request, 36, 20),
            BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(96)),
            BinaryPrimitives.ReadInt64BigEndian(request.AsSpan(72)),
            BinaryPrimitives.ReadInt64BigEndian(request.AsSpan(56)),
            BinaryPrimitives.ReadInt64BigEndian(request.AsSpan(64)),
            BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(92))));
        if (reply.Silent)
        {
            return null;
        }

        byte[] response;
        if (reply.Failure is string failure)
        {
            response = [0, 0, 0, 3, .. transaction, .. Encoding.ASCII.GetBytes(failure)];
        }
        else
        {
            response = new byte[20];
            BinaryPrimitives.WriteInt32BigEndian(response, 1);
            transaction.CopyTo(response.AsSpan(4));
            BinaryPrimitives.WriteInt32BigEndian(response.AsSpan(8), reply.Interval);
            BinaryPrimitives.WriteInt32BigEndian(response.AsSpan(12), reply.Leechers);
            BinaryPrimitives.WriteInt32BigEndian(response.AsSpan(16), reply.Seeders);
        }

        return response;
    }
}
