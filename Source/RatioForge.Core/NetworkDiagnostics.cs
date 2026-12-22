namespace RatioForge;

using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;

public enum NetworkDiagnosticStatus
{
    Passed,
    Warning,
    Failed,
}

/// <summary>One readable result from a tracker connectivity diagnostic.</summary>
public sealed record NetworkDiagnosticResult(
    string Test,
    NetworkDiagnosticStatus Status,
    string Details,
    long ElapsedMilliseconds = 0);

/// <summary>Checks DNS, address families, transport security, and configured proxy connectivity.</summary>
public sealed class NetworkDiagnosticsService
{
    /// <summary>Longest wait for each check.</summary>
    internal TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(15);

    public async Task<IReadOnlyList<NetworkDiagnosticResult>> RunAsync(
        string trackerUrl,
        string localIp = "",
        TrackerProxyOptions? proxy = null,
        CancellationToken cancellationToken = default)
    {
        var results = new List<NetworkDiagnosticResult>();
        if (!Uri.TryCreate(trackerUrl, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme is not ("http" or "https" or "udp"))
        {
            return [new("Tracker URL", NetworkDiagnosticStatus.Failed, "The tracker URL or protocol is invalid.")];
        }

        bool usesProxy = proxy is { Mode: TrackerProxyMode.Http or TrackerProxyMode.Socks5 };
        IPAddress[] addresses = [];
        await CheckAsync(results, "DNS", async token =>
        {
            addresses = await Dns.GetHostAddressesAsync(uri.Host, token).ConfigureAwait(false);
            return $"Resolved {uri.Host} to {addresses.Length} address(es).";
        }, cancellationToken).ConfigureAwait(false);
        if (usesProxy && results[0].Status == NetworkDiagnosticStatus.Failed)
        {
            // The proxy resolves tracker names itself, so announces can still succeed.
            results[0] = results[0] with
            {
                Status = NetworkDiagnosticStatus.Warning,
                Details = $"Not resolved locally; the proxy resolves it. {results[0].Details}",
            };
        }

        AddAddressFamilyResult(results, addresses, AddressFamily.InterNetwork, "IPv4");
        AddAddressFamilyResult(results, addresses, AddressFamily.InterNetworkV6, "IPv6");

        if (usesProxy)
        {
            await TestTcpAsync(results, "Proxy", proxy!.Host, proxy.Port, null, cancellationToken).ConfigureAwait(false);
            if (uri.Scheme is "http" or "https")
            {
                await TestHttpRouteAsync(results, uri, localIp, proxy, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                results.Add(new("Tracker transport", NetworkDiagnosticStatus.Failed,
                    "Configured HTTP/SOCKS proxies cannot relay UDP tracker datagrams."));
            }

            return results;
        }

        if (proxy is { Mode: TrackerProxyMode.System } && uri.Scheme is "http" or "https")
        {
            await TestHttpRouteAsync(results, uri, localIp, proxy, cancellationToken).ConfigureAwait(false);
            return results;
        }

        if (uri.Scheme == "udp")
        {
            await CheckAsync(results, "UDP", async token =>
            {
                await UdpTrackerClient.TestConnectionAsync(trackerUrl, localIp, token).ConfigureAwait(false);
                return "The tracker accepted a BEP 15 connection handshake.";
            }, cancellationToken).ConfigureAwait(false);
            return results;
        }

        int port = uri.IsDefaultPort ? (uri.Scheme == "https" ? 443 : 80) : uri.Port;
        await TestTcpAsync(results, "TCP", uri.Host, port, localIp, cancellationToken).ConfigureAwait(false);
        if (uri.Scheme == "https")
        {
            await TestTlsAsync(results, uri, localIp, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            results.Add(new("TLS", NetworkDiagnosticStatus.Warning, "The tracker uses unencrypted HTTP."));
        }

        return results;
    }

    /// <summary>Runs one check and turns every outcome except the caller's cancellation into a readable result.</summary>
    private async Task CheckAsync(
        ICollection<NetworkDiagnosticResult> results,
        string name,
        Func<CancellationToken, Task<string>> check,
        CancellationToken cancellationToken)
    {
        long started = Stopwatch.GetTimestamp();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            string details = await check(timeout.Token).ConfigureAwait(false);
            results.Add(new(name, NetworkDiagnosticStatus.Passed, details, Elapsed(started)));
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            string details = exception is OperationCanceledException
                ? $"No response within {Timeout.TotalSeconds:0} second(s)."
                : exception.Message;
            results.Add(new(name, NetworkDiagnosticStatus.Failed, details, Elapsed(started)));
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private Task TestHttpRouteAsync(
        ICollection<NetworkDiagnosticResult> results,
        Uri uri,
        string localIp,
        TrackerProxyOptions proxy,
        CancellationToken cancellationToken) =>
        CheckAsync(results, "Proxy route", async token =>
        {
            using HttpClient client = TrackerAnnounceClient.CreateHttpClient(
                NetworkAddressCatalog.ParseOptional(localIp), proxy: proxy);
            using var request = new HttpRequestMessage(HttpMethod.Head, uri);
            using HttpResponseMessage response = await client.SendAsync(request, token).ConfigureAwait(false);
            return response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired
                ? throw new HttpRequestException("The proxy requires valid credentials (HTTP 407).")
                : $"Tracker route responded with HTTP {(int)response.StatusCode}.";
        }, cancellationToken);

    private Task TestTcpAsync(
        ICollection<NetworkDiagnosticResult> results,
        string name,
        string host,
        int port,
        string? localIp,
        CancellationToken cancellationToken) =>
        CheckAsync(results, name, async token =>
        {
            using Socket socket = await ConnectAsync(host, port, localIp, token).ConfigureAwait(false);
            return $"Connected to {host}:{port}.";
        }, cancellationToken);

    private Task TestTlsAsync(
        ICollection<NetworkDiagnosticResult> results,
        Uri uri,
        string localIp,
        CancellationToken cancellationToken) =>
        CheckAsync(results, "TLS", async token =>
        {
            int port = uri.IsDefaultPort ? 443 : uri.Port;
            using Socket socket = await ConnectAsync(uri.Host, port, localIp, token).ConfigureAwait(false);
            await using var stream = new NetworkStream(socket, ownsSocket: false);
            await using var tls = new SslStream(stream, leaveInnerStreamOpen: false);
            await tls.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions { TargetHost = uri.Host },
                token).ConfigureAwait(false);
            return $"Negotiated {tls.SslProtocol}; certificate validation passed.";
        }, cancellationToken);

    /// <summary>Tries every compatible address in turn, as announces do.</summary>
    private async Task<Socket> ConnectAsync(
        string host,
        int port,
        string? localIp,
        CancellationToken cancellationToken)
    {
        IPAddress? local = NetworkAddressCatalog.ParseOptional(localIp);
        IPAddress[] addresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        Exception failure = new SocketException((int)SocketError.AddressFamilyNotSupported);
        foreach (IPAddress remote in addresses.Where(address => local is null || address.AddressFamily == local.AddressFamily))
        {
            // One unresponsive address must leave time for the others.
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attempt.CancelAfter(Timeout / 3);
            var socket = new Socket(remote.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                if (local is not null)
                {
                    socket.Bind(new IPEndPoint(local, 0));
                }

                await socket.ConnectAsync(new IPEndPoint(remote, port), attempt.Token).ConfigureAwait(false);
                return socket;
            }
            catch (Exception exception)
            {
                socket.Dispose();
                cancellationToken.ThrowIfCancellationRequested();
                failure = exception is OperationCanceledException
                    ? new SocketException((int)SocketError.TimedOut)
                    : exception;
            }
        }

        throw failure;
    }

    private static void AddAddressFamilyResult(
        ICollection<NetworkDiagnosticResult> results,
        IEnumerable<IPAddress> addresses,
        AddressFamily family,
        string name)
    {
        int count = addresses.Count(address => address.AddressFamily == family);
        results.Add(new(name,
            count > 0 ? NetworkDiagnosticStatus.Passed : NetworkDiagnosticStatus.Warning,
            count > 0 ? $"{count} {name} address(es) available." : $"No {name} address was returned by DNS."));
    }

    private static long Elapsed(long started) => (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}
