namespace RatioForge.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;

/// <summary>Checks the announce bytes a tracker really receives, and the encodings it may answer with.</summary>
[TestFixture]
public sealed class ProfileHeaderTests
{
    private const string Body = "d8:completei4e10:incompletei2e8:intervali900e5:peers0:e";

    [Test]
    public async Task EveryProfileShouldSendItsProtocolAndHeadersInOrder()
    {
        foreach (ClientProfile profile in ClientProfileCatalog.All)
        {
            (string[] request, TrackerAnnounceResult result) = await AnnounceAsync(profile, Encoding.ASCII.GetBytes(Body));

            // Host is always sent first, and content headers do not apply to a request without a body.
            string[] expected = profile.Definition.Headers
                .Where(header => !header.StartsWith("Host:", StringComparison.Ordinal) &&
                    !header.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            Assert.Multiple(() =>
            {
                Assert.That(result.IsSuccess, Is.True, profile.Name);
                Assert.That(request[0], Does.EndWith(" " + profile.Definition.HttpProtocol), profile.Name);
                Assert.That(request[1], Does.StartWith("Host: 127.0.0.1:"), profile.Name);
                Assert.That(request.Skip(2), Is.EqualTo(expected), profile.Name);
            });
        }
    }

    [TestCase("gzip")]
    [TestCase("x-gzip")]
    [TestCase("deflate")]
    [TestCase("raw deflate")]
    public async Task CompressedResponseShouldBeDecoded(string encoding)
    {
        (_, TrackerAnnounceResult result) = await AnnounceAsync(
            ClientProfileCatalog.Default, Compress(Encoding.ASCII.GetBytes(Body), encoding), encoding.Split(' ')[^1]);

        Assert.That(result, Has.Property("IsSuccess").True.And.Property("IntervalSeconds").EqualTo(900));
    }

    [TestCase("gzip")]
    [TestCase("deflate")]
    public void CompressedResponseShouldStayBoundedOnceDecoded(string encoding)
    {
        byte[] bomb = Encoding.ASCII.GetBytes("8000000:" + new string('a', 8_000_000));

        Assert.That(
            () => AnnounceAsync(ClientProfileCatalog.Default, Compress(bomb, encoding), encoding),
            Throws.Exception.With.Message.Contains("limit"));
    }

    [Test]
    public void UnsupportedEncodingShouldBeReported()
    {
        Assert.That(
            () => AnnounceAsync(ClientProfileCatalog.Default, [1, 2, 3], "br"),
            Throws.TypeOf<InvalidDataException>().With.Message.Contains("'br'"));
    }

    [TestCase("\"headers\": [\"No separator\"]", "header")]
    [TestCase("\"headers\": [\"X-Test: a\\r\\nInjected: b\"]", "header")]
    [TestCase("\"httpProtocol\": \"HTTP/2\"", "HTTP/1.0 or HTTP/1.1")]
    public void InvalidHttpSettingsShouldFailValidation(string setting, string message)
    {
        string json = "{\"clients\":[{\"name\":\"Custom\",\"userAgent\":\"Custom/1\",\"key\":{\"kind\":\"Hex\",\"length\":8}," +
            "\"peerIdPrefix\":\"-CU1000-\",\"peerId\":{\"kind\":\"Hex\",\"length\":12},\"query\":\"port={port}\"," + setting + "}]}";

        Assert.That(
            () => ClientProfileCatalog.ParseDefinitions(json),
            Throws.TypeOf<InvalidDataException>().With.Message.Contains(message));
    }

    private static byte[] Compress(byte[] content, string encoding)
    {
        var output = new MemoryStream();
        using (Stream compressor = encoding switch
        {
            "deflate" => new ZLibStream(output, CompressionMode.Compress),
            "raw deflate" => new DeflateStream(output, CompressionMode.Compress),
            _ => new GZipStream(output, CompressionMode.Compress),
        })
        {
            compressor.Write(content);
        }

        return output.ToArray();
    }

    private static async Task<(string[] Request, TrackerAnnounceResult Result)> AnnounceAsync(
        ClientProfile profile, byte[] body, string encoding = "")
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Task<string[]> serving = ServeAsync(listener, body, encoding);
        var torrent = new TorrentDocument(
            "fixture.torrent", "sample.bin", $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/announce",
            "00112233445566778899aabbccddeeff10203040", 1000, 1);
        using var client = new TrackerAnnounceClient();
        TrackerAnnounceResult result = await client.AnnounceAsync(new TrackerAnnounceOptions(
            torrent, profile, 0, 0, 6881, 50, Proxy: new TrackerProxyOptions(TrackerProxyMode.None)));
        return (await serving, result);
    }

    private static async Task<string[]> ServeAsync(TcpListener listener, byte[] body, string encoding)
    {
        using TcpClient connection = await listener.AcceptTcpClientAsync();
        await using NetworkStream stream = connection.GetStream();
        using var reader = new StreamReader(stream, Encoding.Latin1, leaveOpen: true);
        var lines = new List<string>();
        while (await reader.ReadLineAsync() is { Length: > 0 } line)
        {
            lines.Add(line);
        }

        string contentEncoding = encoding.Length > 0 ? $"Content-Encoding: {encoding}\r\n" : string.Empty;
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"HTTP/1.1 200 OK\r\n{contentEncoding}Content-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
        await stream.WriteAsync(body);
        return lines.ToArray();
    }
}
