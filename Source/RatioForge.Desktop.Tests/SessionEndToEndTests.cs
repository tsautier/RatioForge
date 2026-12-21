namespace RatioForge.Desktop.Tests;

using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using NUnit.Framework;

/// <summary>Drives real sessions through the main window's buttons and timer against loopback trackers.</summary>
public sealed class SessionEndToEndTests
{
    private const long Size = 1024 * 1024;

    [AvaloniaTest]
    [TestCase("http")]
    [TestCase("udp")]
    public async Task CompleteSessionShouldAnnounceEveryStage(string protocol)
    {
        using FakeTracker tracker = protocol == "udp" ? new FakeUdpTracker() : new FakeHttpTracker();
        using SessionHarness session = await SessionHarness.CreateAsync(
            new ApplicationSettings { UploadRateKib = 500, DownloadRateKib = 700, Port = 51413, PeerCount = 80 },
            tracker.AnnounceUrl);

        session.Click("StartButton");
        await session.WaitFor(() => tracker.Events.Contains("completed") && session.Idle, "the completed event");
        session.Click("ManualUpdateButton");
        await session.WaitFor(() => tracker.Announces.Length == 3 && session.Idle, "the manual update");
        session.Click("StopButton");
        await session.WaitFor(() => session.Enabled("StartButton"), "the session to stop");

        ReceivedAnnounce[] announces = tracker.Announces;
        Assert.That(tracker.Events, Is.EqualTo(new[] { "started", "completed", "update", "stopped" }));
        Assert.Multiple(() =>
        {
            Assert.That(announces.Select(announce => announce.InfoHash), Is.All.EqualTo(session.InfoHash));
            Assert.That(announces.Select(announce => announce.PeerId).Distinct().Count(), Is.EqualTo(1));
            Assert.That(announces[0].PeerId, Has.Length.EqualTo(40));
            Assert.That(announces.Select(announce => announce.Port), Is.All.EqualTo(51413));
            Assert.That(announces.Select(announce => announce.NumWant), Is.EqualTo(new[] { 80, 80, 80, 0 }));
            Assert.That(announces[0], Has.Property("Uploaded").Zero.And.Property("Downloaded").Zero.And.Property("Left").EqualTo(Size));
            Assert.That(announces.Skip(1).Select(announce => announce.Downloaded), Is.All.EqualTo(Size));
            Assert.That(announces.Skip(1).Select(announce => announce.Left), Is.All.Zero);
            Assert.That(announces.Select(announce => announce.Uploaded), Is.Ordered);
            Assert.That(announces[1].Uploaded, Is.Positive);
            Assert.That(session.Text("StatusText"), Is.EqualTo("Stopped"));
            Assert.That(session.Text("CompletionText"), Is.EqualTo("Completed 100%"));
            Assert.That(session.Enabled("StopButton"), Is.False);
            Assert.That(session.History.Select(row => row.Event), Is.EqualTo(new[] { "stopped", "update", "completed", "started" }));
            Assert.That(session.History.Select(row => row.Protocol), Is.All.EqualTo(protocol.ToUpperInvariant()));
        });
    }

    [AvaloniaTest]
    public async Task SessionShouldStayOnTheTrackerThatAcceptedIt()
    {
        using var rejecting = new FakeHttpTracker { Policy = _ => new TrackerReply(Failure: "unregistered torrent") };
        using var accepting = new FakeUdpTracker();
        using SessionHarness session = await SessionHarness.CreateAsync(new ApplicationSettings(), ClosedTracker(), rejecting.AnnounceUrl, accepting.AnnounceUrl);

        session.Click("StartButton");
        await session.WaitFor(() => accepting.Announces.Length == 1 && session.Idle, "the failover");
        session.Click("ManualUpdateButton");
        await session.WaitFor(() => accepting.Announces.Length == 2 && session.Idle, "the manual update");
        session.Click("StopButton");
        await session.WaitFor(() => session.Enabled("StartButton"), "the session to stop");

        Assert.Multiple(() =>
        {
            Assert.That(rejecting.Events, Is.EqualTo(new[] { "started" }));
            Assert.That(accepting.Events, Is.EqualTo(new[] { "started", "update", "stopped" }));
            Assert.That(session.Text("TrackerText"), Does.EndWith("(3/3)"));
            Assert.That(session.History, Has.Length.EqualTo(5));
            Assert.That(session.Activity, Has.Some.Contains("Tracker failover selected candidate 3 of 3."));
        });
    }

    [AvaloniaTest]
    public async Task RejectedStartShouldStopTheSession()
    {
        using var tracker = new FakeHttpTracker { Policy = _ => new TrackerReply(Failure: "unregistered torrent") };
        using SessionHarness session = await SessionHarness.CreateAsync(new ApplicationSettings { StopOnTrackerFailure = true }, tracker.AnnounceUrl);

        session.Click("StartButton");
        await session.WaitFor(() => tracker.Announces.Length == 2 && session.Enabled("StartButton"), "the automatic stop");

        Assert.Multiple(() =>
        {
            Assert.That(tracker.Events, Is.EqualTo(new[] { "started", "stopped" }));
            Assert.That(session.Text("StatusText"), Is.EqualTo("Stopped after tracker rejection"));
            Assert.That(session.Activity, Has.Some.Contains("unregistered torrent"));
        });
    }

    [AvaloniaTest]
    public async Task StopConditionShouldEndTheSessionFromTheTimer()
    {
        using var tracker = new FakeHttpTracker();
        using SessionHarness session = await SessionHarness.CreateAsync(
            new ApplicationSettings { StopCondition = SessionStopCondition.AfterDuration, StopValue = 2 }, tracker.AnnounceUrl);

        session.Click("StartButton");
        await session.WaitFor(() => tracker.Announces.Length == 2 && session.Enabled("StartButton"), "the automatic stop");

        Assert.Multiple(() =>
        {
            Assert.That(tracker.Events, Is.EqualTo(new[] { "started", "stopped" }));
            Assert.That(session.Text("StatusText"), Is.EqualTo("Stopped automatically"));
        });
    }

    [AvaloniaTest]
    public async Task ScheduledAnnounceShouldBeSentWhenTheIntervalElapses()
    {
        using var tracker = new FakeHttpTracker();
        using SessionHarness session = await SessionHarness.CreateAsync(new ApplicationSettings(), tracker.AnnounceUrl);

        session.Click("StartButton");
        await session.WaitFor(() => tracker.Announces.Length == 1 && session.Idle, "the started event");
        TimeSpan scheduled = session.NextAnnounce - DateTimeOffset.UtcNow;
        session.NextAnnounce = DateTimeOffset.UtcNow; // The shortest interval is 30 s: skip the wait.
        await session.WaitFor(() => tracker.Announces.Length == 2 && session.Idle, "the scheduled announce");

        Assert.Multiple(() =>
        {
            Assert.That(scheduled.TotalSeconds, Is.EqualTo(900).Within(10));
            Assert.That(tracker.Events, Is.EqualTo(new[] { "started", "update" }));
            Assert.That(session.NextAnnounce, Is.GreaterThan(DateTimeOffset.UtcNow.AddSeconds(800)));
        });
    }

    [AvaloniaTest]
    public async Task UploadShouldPauseWhileTheSwarmHasNoLeechers()
    {
        using var tracker = new FakeHttpTracker { Policy = _ => new TrackerReply(Leechers: 0) };
        using SessionHarness session = await SessionHarness.CreateAsync(
            new ApplicationSettings { UploadRateKib = 500, DownloadRateKib = 10, PauseUploadWhenNoLeechers = true }, tracker.AnnounceUrl);

        session.Click("StartButton");
        await session.WaitFor(() => tracker.Announces.Length == 1 && session.Idle, "the started event");
        long uploaded = session.Counters.Uploaded;
        long downloaded = session.Counters.Downloaded;
        await session.WaitFor(() => session.Counters.Downloaded > downloaded, "the timer to advance");

        Assert.Multiple(() =>
        {
            Assert.That(session.Counters.Uploaded, Is.EqualTo(uploaded));
            Assert.That(session.Activity, Has.Some.Contains("Upload paused"));
        });
    }

    [AvaloniaTest]
    public async Task StopShouldNotWaitForAnAnnounceThatNeverReturns()
    {
        using var tracker = new FakeHttpTracker { Policy = announce => new TrackerReply(Silent: announce.Event == "started") };
        using SessionHarness session = await SessionHarness.CreateAsync(new ApplicationSettings(), tracker.AnnounceUrl);

        session.Click("StartButton");
        await session.WaitFor(() => tracker.Announces.Length == 1, "the started event");
        session.Click("StopButton");
        await session.WaitFor(() => session.Enabled("StartButton"), "the session to stop");

        Assert.Multiple(() =>
        {
            Assert.That(tracker.Events, Is.EqualTo(new[] { "started", "stopped" }));
            Assert.That(session.Text("StatusText"), Is.EqualTo("Stopped"));
        });
    }

    [AvaloniaTest]
    public async Task ResetShouldStopThenStartAgainWithANewIdentity()
    {
        using var tracker = new FakeHttpTracker();
        using SessionHarness session = await SessionHarness.CreateAsync(new ApplicationSettings { DownloadRateKib = 100 }, tracker.AnnounceUrl);

        session.Click("StartButton");
        await session.WaitFor(() => session.Counters.Downloaded > 0 && session.Idle, "some progress");
        session.Click("ResetSessionButton");
        await session.WaitFor(() => session.Text("StatusText") == "Session reset", "the reset");
        session.Click("StartButton");
        await session.WaitFor(() => tracker.Announces.Length == 3 && session.Idle, "the second session");

        ReceivedAnnounce[] announces = tracker.Announces;
        Assert.Multiple(() =>
        {
            Assert.That(tracker.Events, Is.EqualTo(new[] { "started", "stopped", "started" }));
            Assert.That(announces[1].Downloaded, Is.Positive);
            Assert.That(announces[2], Has.Property("Uploaded").Zero.And.Property("Downloaded").Zero.And.Property("Left").EqualTo(Size));
            Assert.That(announces[2].PeerId, Is.Not.EqualTo(announces[0].PeerId));
        });
    }

    private static string ClosedTracker()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/announce";
    }

    /// <summary>A main window with isolated settings and a real torrent file loaded from disk.</summary>
    private sealed class SessionHarness : IDisposable
    {
        private readonly MainWindow window = new();
        private readonly string torrentPath = Path.Combine(Path.GetTempPath(), $"ratioforge-e2e-{Guid.NewGuid():N}.torrent");

        private SessionHarness(ApplicationSettings settings, string[] trackers)
        {
            // The window reads the machine's saved settings: replace them so results do not depend on it.
            Field("settings").SetValue(window, settings);
            Invoke("ApplySettings");

            string info = $"d6:lengthi{Size}e4:name10:sample.bin12:piece lengthi{Size}e6:pieces20:{new string('p', 20)}e";
            string tiers = string.Concat(trackers.Select(tracker => $"l{Bencode(tracker)}e"));
            File.WriteAllText(
                torrentPath, $"d8:announce{Bencode(trackers[0])}13:announce-listl{tiers}e4:info{info}e", Encoding.ASCII);
            InfoHash = Convert.ToHexString(SHA1.HashData(Encoding.ASCII.GetBytes(info))).ToLowerInvariant();
            Invoke("LoadTorrentAsync", torrentPath);
        }

        public static async Task<SessionHarness> CreateAsync(ApplicationSettings settings, params string[] trackers)
        {
            var session = new SessionHarness(settings, trackers);
            await session.WaitFor(() => session.Text("StatusText") == "Torrent loaded", "the torrent to load");
            return session;
        }

        public string InfoHash { get; }

        public bool Idle => Field("announcing").GetValue(window) is false;

        public SessionTransferCounters Counters => (SessionTransferCounters)Field("counters").GetValue(window)!;

        public DateTimeOffset NextAnnounce
        {
            get => (DateTimeOffset)Field("nextAnnounce").GetValue(window)!;
            set => Field("nextAnnounce").SetValue(window, value);
        }

        public AnnounceHistoryRow[] History =>
            window.FindControl<ListBox>("AnnounceHistoryList")!.ItemsSource!.Cast<AnnounceHistoryRow>().ToArray();

        public string[] Activity => window.FindControl<ListBox>("ActivityList")!.ItemsSource!.Cast<string>().ToArray();

        public string? Text(string name) => window.FindControl<TextBlock>(name)!.Text;

        public bool Enabled(string name) => window.FindControl<Button>(name)!.IsEnabled;

        public void Click(string name)
        {
            Assert.That(Enabled(name), Is.True, $"{name} should be enabled.");
            window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        /// <summary>Yields to the dispatcher so the window's own timer and continuations run.</summary>
        public async Task WaitFor(Func<bool> condition, string description)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline)
                {
                    Assert.Fail($"Timed out waiting for {description}. Activity:\n{string.Join('\n', Activity)}");
                }

                await Task.Delay(10);
            }
        }

        public void Dispose()
        {
            Invoke("StopActiveSession");
            File.Delete(torrentPath);
        }

        private static string Bencode(string value) => $"{value.Length}:{value}";

        private static FieldInfo Field(string name) =>
            typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

        private void Invoke(string name, params object[] arguments) =>
            typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, arguments);
    }
}
