namespace RatioForge.Desktop.Tests;

using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using NUnit.Framework;

/// <summary>Opens the diagnostics and update windows against loopback trackers and a simulated GitHub.</summary>
[NonParallelizable]
public sealed class NetworkAndUpdateWindowTests
{
    private static readonly TrackerProxyOptions NoProxy = new(TrackerProxyMode.None);

    [AvaloniaTest]
    public async Task DiagnosticsShouldListEveryTrackerWithoutRevealingItsPasskey()
    {
        using var http = new FakeHttpTracker();
        using var udp = new FakeUdpTracker();
        var window = new NetworkDiagnosticsWindow([http.AnnounceUrl + "?passkey=top-secret", udp.AnnounceUrl], string.Empty, NoProxy);
        window.Show();

        await WaitForAsync(() => Summary(window) == "2 tracker(s) checked successfully.", () => Summary(window));

        DiagnosticRow[] rows = Rows(window);
        Assert.Multiple(() =>
        {
            Assert.That(rows.Count(row => row.Test == "Tracker"), Is.EqualTo(2));
            Assert.That(rows.Select(row => row.Test), Does.Contain("TCP").And.Contain("UDP"));
            Assert.That(string.Join('\n', rows.Select(row => row.ToString())), Does.Not.Contain("top-secret"));
        });
        Click(window, "Close");
        Assert.That(window.IsVisible, Is.False);
    }

    [AvaloniaTest]
    public async Task DiagnosticsShouldAskForATorrentWhenThereIsNoTracker()
    {
        var window = new NetworkDiagnosticsWindow();
        window.Show();

        await WaitForAsync(() => Summary(window).StartsWith("Open a torrent", StringComparison.Ordinal), () => Summary(window));
        window.Close();
    }

    [AvaloniaTest]
    public async Task DiagnosticsShouldCountFailuresAndContinueWithTheNextTracker()
    {
        using var broken = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        Task answer = Task.Run(async () =>
        {
            UdpReceiveResult request = await broken.ReceiveAsync();
            await broken.SendAsync(new byte[] { 1, 2, 3 }, request.RemoteEndPoint);
        });
        using var healthy = new FakeUdpTracker();
        string url = $"udp://127.0.0.1:{((IPEndPoint)broken.Client.LocalEndPoint!).Port}/announce";
        var window = new NetworkDiagnosticsWindow([url, healthy.AnnounceUrl], string.Empty, NoProxy);
        window.Show();

        await WaitForAsync(() => Summary(window) == "Checks completed with 1 failure(s).", () => Summary(window));
        await answer;

        Assert.That(Rows(window).Where(row => row.Test == "UDP").Select(row => row.Status), Is.EqualTo(new[] { "Failed", "Passed" }));
        window.Close();
    }

    [AvaloniaTest]
    public async Task ClosingTheWindowShouldStopTheRemainingChecks()
    {
        using var first = new TcpListener(IPAddress.Loopback, 0);
        using var second = new TcpListener(IPAddress.Loopback, 0);
        first.Start();
        second.Start();
        var window = new NetworkDiagnosticsWindow([Url("https", first), Url("http", second)], string.Empty, NoProxy);
        window.Show();
        using TcpClient tcpCheck = await first.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(10));
        using TcpClient tlsCheck = await first.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(10));

        window.Close();
        tlsCheck.Dispose();
        await Task.Delay(1000);

        Assert.That(second.Pending(), Is.False, "The second tracker was contacted after the window was closed.");
    }

    [AvaloniaTest]
    [TestCase("Open release", UpdateDialogAction.OpenRelease)]
    [TestCase("Download verified update", UpdateDialogAction.Download)]
    [TestCase("OK", UpdateDialogAction.Close)]
    public async Task UpdateDialogShouldReturnTheChosenAction(string button, UpdateDialogAction expected)
    {
        var owner = new Window();
        owner.Show();
        var dialog = new UpdateCheckWindow("Update available", "Version 9.", true, "Notes", canDownload: true);
        Task<UpdateDialogAction> result = dialog.ShowDialog<UpdateDialogAction>(owner);

        Click(dialog, button);

        Assert.That(await result, Is.EqualTo(expected));
        owner.Close();
    }

    [AvaloniaTest]
    [TestCase("v99.0.0", "Update available", true)]
    [TestCase("v0.0.1", "RatioForge is up to date", false)]
    [TestCase(null, "Update check failed", false)]
    public async Task ManualCheckShouldDescribeThePublishedRelease(string? tag, string expectedTitle, bool offered)
    {
        MainWindow main = OpenMainWindow(tag);

        UpdateCheckWindow dialog = await CheckManuallyAsync(main);

        Assert.Multiple(() =>
        {
            Assert.That(Find<TextBlock>(dialog, "DialogTitleText").Text, Is.EqualTo(expectedTitle));
            Assert.That(Find<Button>(dialog, "OpenReleaseButton").IsVisible, Is.EqualTo(offered));
            Assert.That(Find<Button>(dialog, "DownloadButton").IsVisible, Is.EqualTo(offered));
            Assert.That(Find<TextBox>(dialog, "ReleaseNotesText").IsVisible, Is.EqualTo(tag is not null));
            Assert.That(Find<Button>(main, "UpdateButton").IsVisible, Is.EqualTo(offered));
        });
        Click(dialog, "OK");
        main.Close();
    }

    [AvaloniaTest]
    public async Task FailedDownloadShouldBeReportedInTheMainWindow()
    {
        // The checksum manifest answers 404, so nothing is ever written to the Downloads folder.
        MainWindow main = OpenMainWindow("v99.0.0");
        UpdateCheckWindow dialog = await CheckManuallyAsync(main);

        Click(dialog, "Download verified update");

        TextBlock status = Find<TextBlock>(main, "StatusText");
        await WaitForAsync(() => status.Text == "Update download failed", () => status.Text);
        main.Close();
    }

    [AvaloniaTest]
    [TestCase(true)]
    [TestCase(false)]
    public async Task VerifiedDownloadShouldBeReportedEvenWhenItCannotBeOpened(bool canOpen)
    {
        string directory = Path.Combine(Path.GetTempPath(), $"ratioforge-update-{Guid.NewGuid():N}");
        try
        {
            MainWindow main = OpenMainWindow("v99.0.0", servesPackage: true);
            string? opened = null;
            SetField(main, "updateDirectory", directory);
            SetField(main, "openFile", (Action<string>)(path =>
            {
                opened = path;
                if (!canOpen)
                {
                    throw new System.ComponentModel.Win32Exception("No application is associated.");
                }
            }));
            UpdateCheckWindow dialog = await CheckManuallyAsync(main);

            Click(dialog, "Download verified update");
            await WaitForAsync(() => opened is not null, () => Find<TextBlock>(main, "StatusText").Text);
            await Task.Delay(100);

            string activity = string.Join('\n', Find<ListBox>(main, "ActivityList").Items.Cast<object>());
            Assert.Multiple(() =>
            {
                Assert.That(Directory.GetFiles(directory), Is.EqualTo(new[] { opened }));
                Assert.That(Find<TextBlock>(main, "StatusText").Text, Is.EqualTo("Update downloaded and verified"));
                Assert.That(activity.Contains("open it from the Downloads folder", StringComparison.Ordinal), Is.EqualTo(!canOpen));
            });
            main.Close();
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [AvaloniaTest]
    public async Task AutomaticCheckShouldStaySilentWhenGitHubIsUnreachable()
    {
        MainWindow main = OpenMainWindow(tag: null);
        string? status = Find<TextBlock>(main, "StatusText").Text;

        await Task.Delay(300);

        Assert.Multiple(() =>
        {
            Assert.That(main.OwnedWindows, Is.Empty);
            Assert.That(Find<TextBlock>(main, "StatusText").Text, Is.EqualTo(status));
            Assert.That(Find<Button>(main, "UpdateButton").IsVisible, Is.False);
        });
        main.Close();
    }

    private static MainWindow OpenMainWindow(string? tag, bool servesPackage = false)
    {
        var main = new MainWindow();
        var http = new HttpClient(new FakeGitHub(tag, servesPackage));
        SetField(main, "updateChecker", new ReleaseUpdateChecker(http));
        SetField(main, "updateDownloader", new ReleasePackageDownloader(http));
        main.Show();
        return main;
    }

    private static async Task<UpdateCheckWindow> CheckManuallyAsync(MainWindow main)
    {
        typeof(MainWindow).GetMethod("CheckForUpdates_Click", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(main, [null, new RoutedEventArgs()]);
        await WaitForAsync(() => main.OwnedWindows.Count == 1, () => "no dialog");
        return (UpdateCheckWindow)main.OwnedWindows[0];
    }

    private static void SetField(MainWindow window, string name, object value) =>
        typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);

    private static async Task WaitForAsync(Func<bool> condition, Func<string?> state)
    {
        for (int attempt = 0; attempt < 200 && !condition(); attempt++)
        {
            await Task.Delay(50);
        }

        Assert.That(condition(), Is.True, () => $"Last state: {state()}");
    }

    private static string Url(string scheme, TcpListener listener) =>
        $"{scheme}://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/announce";

    private static string Summary(NetworkDiagnosticsWindow window) => Find<TextBlock>(window, "SummaryText").Text ?? string.Empty;

    private static DiagnosticRow[] Rows(NetworkDiagnosticsWindow window) =>
        Find<ListBox>(window, "ResultsList").Items.Cast<DiagnosticRow>().ToArray();

    private static T Find<T>(Window window, string name)
        where T : Control =>
        window.FindControl<T>(name) ?? throw new InvalidOperationException($"{name} not found.");

    private static void Click(Window window, string content) =>
        window.GetLogicalDescendants().OfType<Button>().Single(button => button.Content as string == content)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private sealed class FakeGitHub(string? tag, bool servesPackage) : HttpMessageHandler
    {
        private static readonly string ArchiveName =
            $"RatioForge-9-{ReleaseUpdateChecker.CurrentRuntimeIdentifier()}{(OperatingSystem.IsWindows() ? ".zip" : ".tar.gz")}";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (servesPackage && url.StartsWith("https://github.invalid/", StringComparison.Ordinal))
            {
                string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("x"u8));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(url.EndsWith(".sha256", StringComparison.Ordinal) ? $"{hash}  {ArchiveName}\n" : "x"),
                });
            }

            if (tag is null || url != ReleaseUpdateChecker.LatestReleaseApiUrl)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            string runtime = ReleaseUpdateChecker.CurrentRuntimeIdentifier();
            string Asset(string name) => $$"""{ "name": "{{name}}", "browser_download_url": "https://github.invalid/{{name}}", "size": 1 }""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""
                    { "tag_name": "{{tag}}", "html_url": "https://github.invalid/release", "body": "Release notes",
                      "assets": [{{Asset(ArchiveName)}}, {{Asset($"RatioForge-9-{runtime}.sha256")}}] }
                    """),
            });
        }
    }
}
