namespace RatioForge.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

/// <summary>Runs the connectivity diagnostic against loopback servers that behave well, badly, or not at all.</summary>
public sealed class NetworkDiagnosticsTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(8);

    [Test]
    public async Task ReachableHttpTrackerShouldPassWithAnEncryptionWarning()
    {
        using var server = new LoopbackServer((_, _) => Task.CompletedTask);

        IReadOnlyList<NetworkDiagnosticResult> results = await RunAsync($"http://127.0.0.1:{server.Port}/announce");

        Assert.Multiple(() =>
        {
            Assert.That(results.Select(result => result.Test), Is.EqualTo(new[] { "DNS", "IPv4", "IPv6", "TCP", "TLS" }));
            Assert.That(Status(results, "DNS"), Is.EqualTo(NetworkDiagnosticStatus.Passed));
            Assert.That(Status(results, "IPv4"), Is.EqualTo(NetworkDiagnosticStatus.Passed));
            Assert.That(Status(results, "IPv6"), Is.EqualTo(NetworkDiagnosticStatus.Warning));
            Assert.That(Status(results, "TCP"), Is.EqualTo(NetworkDiagnosticStatus.Passed));
            Assert.That(Status(results, "TLS"), Is.EqualTo(NetworkDiagnosticStatus.Warning));
        });
    }

    [Test]
    public async Task ClosedPortShouldFailTheTcpCheck()
    {
        int port;
        using (var server = new LoopbackServer((_, _) => Task.CompletedTask))
        {
            port = server.Port;
        }

        Assert.That(Status(await RunAsync($"http://127.0.0.1:{port}/announce"), "TCP"), Is.EqualTo(NetworkDiagnosticStatus.Failed));
    }

    [Test]
    public async Task EveryResolvedAddressShouldBeTriedLikeAnnouncesDo()
    {
        // localhost usually resolves to ::1 first, where nothing listens.
        using var server = new LoopbackServer((_, _) => Task.CompletedTask);

        Assert.That(Status(await RunAsync($"http://localhost:{server.Port}/announce", timeout: TimeSpan.FromSeconds(15)), "TCP"),
            Is.EqualTo(NetworkDiagnosticStatus.Passed));
    }

    [Test]
    public async Task UntrustedCertificateShouldFailTheTlsCheck()
    {
        using var key = RSA.Create(2048);
        using X509Certificate2 created = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
        using var server = new LoopbackServer(async (stream, _) =>
        {
            await using var tls = new SslStream(stream);
            await tls.AuthenticateAsServerAsync(certificate);
        });

        IReadOnlyList<NetworkDiagnosticResult> results = await RunAsync($"https://127.0.0.1:{server.Port}/announce");

        Assert.Multiple(() =>
        {
            Assert.That(Status(results, "TCP"), Is.EqualTo(NetworkDiagnosticStatus.Passed));
            Assert.That(Status(results, "TLS"), Is.EqualTo(NetworkDiagnosticStatus.Failed));
        });
    }

    [Test]
    public async Task ServerThatNeverAnswersTlsShouldBeReportedAsATimeout()
    {
        using var server = new LoopbackServer((_, stopping) => Task.Delay(Timeout.Infinite, stopping));

        AssertTimedOut(await RunAsync($"https://127.0.0.1:{server.Port}/announce", timeout: TimeSpan.FromSeconds(1)), "TLS");
    }

    [Test]
    public async Task SilentUdpTrackerShouldBeReportedAsATimeout()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));

        AssertTimedOut(await RunAsync(UdpUrl(server), timeout: TimeSpan.FromSeconds(1)), "UDP");
    }

    [Test]
    public async Task InvalidUdpAnswerShouldBeReportedInsteadOfThrown()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        Task answer = Task.Run(async () =>
        {
            UdpReceiveResult request = await server.ReceiveAsync();
            await server.SendAsync(new byte[] { 1, 2, 3 }, request.RemoteEndPoint);
        });

        IReadOnlyList<NetworkDiagnosticResult> results = await RunAsync(UdpUrl(server));
        await answer;

        Assert.That(Status(results, "UDP"), Is.EqualTo(NetworkDiagnosticStatus.Failed));
    }

    [Test]
    public async Task InvalidSourceAddressShouldBeReportedInsteadOfThrown()
    {
        using var server = new LoopbackServer((_, _) => Task.CompletedTask);

        Assert.That(Status(await RunAsync($"http://127.0.0.1:{server.Port}/announce", localIp: "not-an-address"), "TCP"),
            Is.EqualTo(NetworkDiagnosticStatus.Failed));
    }

    [Test]
    public async Task IncompleteProxyShouldBeReportedInsteadOfThrown()
    {
        IReadOnlyList<NetworkDiagnosticResult> results = await RunAsync(
            "http://127.0.0.1:9/announce", proxy: new TrackerProxyOptions(TrackerProxyMode.Http, "127.0.0.1", 0));

        Assert.That(Status(results, "Proxy route"), Is.EqualTo(NetworkDiagnosticStatus.Failed));
    }

    [Test]
    [TestCase("200 OK", NetworkDiagnosticStatus.Passed)]
    [TestCase("405 Method Not Allowed", NetworkDiagnosticStatus.Passed)]
    [TestCase("407 Proxy Authentication Required", NetworkDiagnosticStatus.Failed)]
    public async Task ProxyRouteShouldDistinguishTheTrackerFromARefusingProxy(string status, NetworkDiagnosticStatus expected)
    {
        using LoopbackServer proxy = HttpServer(status);

        IReadOnlyList<NetworkDiagnosticResult> results = await RunAsync("http://127.0.0.1:9/announce", proxy: Proxy(proxy));

        Assert.Multiple(() =>
        {
            Assert.That(Status(results, "Proxy"), Is.EqualTo(NetworkDiagnosticStatus.Passed));
            Assert.That(Status(results, "Proxy route"), Is.EqualTo(expected));
        });
    }

    [Test]
    public async Task HostResolvedOnlyByTheProxyShouldNotCountAsAFailure()
    {
        using LoopbackServer proxy = HttpServer("200 OK");

        IReadOnlyList<NetworkDiagnosticResult> results = await RunAsync("http://tracker.invalid/announce", proxy: Proxy(proxy));

        Assert.Multiple(() =>
        {
            Assert.That(Status(results, "DNS"), Is.EqualTo(NetworkDiagnosticStatus.Warning));
            Assert.That(Status(results, "Proxy route"), Is.EqualTo(NetworkDiagnosticStatus.Passed));
        });
    }

    [Test]
    public async Task UdpTrackerBehindAProxyShouldBeReportedAsUnsupported()
    {
        using LoopbackServer proxy = HttpServer("200 OK");

        Assert.That(Status(await RunAsync("udp://127.0.0.1:9/announce", proxy: Proxy(proxy)), "Tracker transport"),
            Is.EqualTo(NetworkDiagnosticStatus.Failed));
    }

    [Test]
    public void CancellationShouldStopTheDiagnosticInsteadOfReportingFailures()
    {
        using var server = new LoopbackServer((_, stopping) => Task.Delay(Timeout.Infinite, stopping));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        Assert.That(
            async () => await new NetworkDiagnosticsService()
                .RunAsync($"https://127.0.0.1:{server.Port}/announce", cancellationToken: cancellation.Token).WaitAsync(Limit),
            Throws.InstanceOf<OperationCanceledException>());
    }

    private static Task<IReadOnlyList<NetworkDiagnosticResult>> RunAsync(
        string url, string localIp = "", TrackerProxyOptions? proxy = null, TimeSpan? timeout = null)
    {
        var service = new NetworkDiagnosticsService { Timeout = timeout ?? TimeSpan.FromSeconds(6) };
        return service.RunAsync(url, localIp, proxy).WaitAsync(timeout > Limit ? timeout.Value * 2 : Limit);
    }

    private static NetworkDiagnosticStatus Status(IEnumerable<NetworkDiagnosticResult> results, string test) =>
        results.Single(result => result.Test == test).Status;

    private static void AssertTimedOut(IEnumerable<NetworkDiagnosticResult> results, string test)
    {
        NetworkDiagnosticResult result = results.Single(candidate => candidate.Test == test);
        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(NetworkDiagnosticStatus.Failed));
            Assert.That(result.Details, Is.EqualTo("No response within 1 second(s)."));
        });
    }

    private static string UdpUrl(UdpClient server) => $"udp://127.0.0.1:{((IPEndPoint)server.Client.LocalEndPoint!).Port}/announce";

    private static TrackerProxyOptions Proxy(LoopbackServer server) => new(TrackerProxyMode.Http, "127.0.0.1", server.Port);

    private static LoopbackServer HttpServer(string status) => new(async (stream, stopping) =>
    {
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        string? line;
        do
        {
            line = await reader.ReadLineAsync(stopping);
        }
        while (!string.IsNullOrEmpty(line));

        if (line is not null)
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), stopping);
        }
    });

    private sealed class LoopbackServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stopping = new();

        public LoopbackServer(Func<NetworkStream, CancellationToken, Task> serve)
        {
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _ = AcceptAsync(serve);
        }

        public int Port { get; }

        public void Dispose()
        {
            stopping.Cancel();
            listener.Dispose();
        }

        private async Task AcceptAsync(Func<NetworkStream, CancellationToken, Task> serve)
        {
            while (true)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(stopping.Token);
                _ = ServeAsync(client, serve);
            }
        }

        private async Task ServeAsync(TcpClient client, Func<NetworkStream, CancellationToken, Task> serve)
        {
            using (client)
            {
                await serve(client.GetStream(), stopping.Token);
            }
        }
    }
}
