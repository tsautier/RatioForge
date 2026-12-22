namespace RatioForge.Desktop;

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

public partial class MainWindow : Window
{
    private const string RepositoryUrl = "https://github.com/tsautier/RatioForge";
    private const string NewIssueUrl = RepositoryUrl + "/issues/new/choose";
    private const string LatestReleaseUrl = RepositoryUrl + "/releases/latest";
    private readonly ObservableCollection<string> activity = [];
    private readonly ObservableCollection<AnnounceHistoryRow> announceHistory = [];
    private readonly ObservableCollection<AnnounceHistoryRow> filteredAnnounceHistory = [];
    private readonly DispatcherTimer timer;
    private readonly TrackerAnnounceClient announceClient = new();
    private readonly ReleaseUpdateChecker updateChecker = new();
    private readonly ReleasePackageDownloader updateDownloader = new();
    private readonly string updateDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    private readonly Action<string> openFile = path => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    private readonly ApplicationSettings settings;
    private readonly string currentVersion;
    private ClientIdentity? clientIdentity;
    private TorrentDocument? torrent;
    private CancellationTokenSource? sessionCancellation;
    private readonly SessionTransferCounters counters = new();
    private DateTimeOffset nextAnnounce;
    private DateTimeOffset sessionStarted;
    private bool announcing;
    private bool updatingTrackerDisplay;
    private bool closingInProgress;
    private bool allowClose;
    private int sessionGeneration;
    private Task? endingSession;
    private string availableReleaseUrl = LatestReleaseUrl;
    private ReleaseUpdateResult? availableUpdate;
    private int activeTrackerIndex;
    private DateTimeOffset clientKeyGeneratedAt;

    public MainWindow()
    {
        InitializeComponent();
        settings = ApplicationSettingsStore.Load();
        ActivityList.ItemsSource = activity;
        AnnounceHistoryList.ItemsSource = filteredAnnounceHistory;
        HistoryEventFilter.ItemsSource = new[] { "All events", "started", "update", "completed", "stopped" };
        HistoryProtocolFilter.ItemsSource = new[] { "All protocols", "HTTP", "HTTPS", "UDP" };
        HistoryStatusFilter.ItemsSource = new[] { "All statuses", "Success", "Error" };
        HistoryEventFilter.SelectedIndex = 0;
        HistoryProtocolFilter.SelectedIndex = 0;
        HistoryStatusFilter.SelectedIndex = 0;
        ClientCombo.ItemsSource = ClientProfileCatalog.All;
        ApplySettings();
        PlatformText.Text = $".NET 10 / {GetPlatformName()}";
        currentVersion = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        VersionText.Text = "v" + currentVersion;
        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += Timer_Tick;
        ResetTransferCounters();
        AddActivity("Ready. Open a torrent file to configure a session.");
        AddDebug($"Application started on {Environment.OSVersion}; log file: {DebugLogStore.DefaultPath}");
        AddDebug($"Runtime: framework={RuntimeInformation.FrameworkDescription}; process_architecture={RuntimeInformation.ProcessArchitecture}; os_architecture={RuntimeInformation.OSArchitecture}; processors={Environment.ProcessorCount}");
        AddDebug($"Network: ipv6_supported={Socket.OSSupportsIPv6}; local_addresses={string.Join(',', NetworkAddressCatalog.GetLocalAddresses())}");
        AddDebug($"Settings: client={settings.DefaultProfileName}; source_address={(string.IsNullOrEmpty(settings.LocalAddress) ? "automatic" : settings.LocalAddress)}; port={settings.Port}; peers={settings.PeerCount}; interval={settings.IntervalSeconds}; proxy={settings.ProxyMode}; random_upload={settings.RandomizeUpload}; random_download={settings.RandomizeDownload}");
        if (!string.IsNullOrEmpty(ClientProfileCatalog.LoadWarning))
        {
            AddActivity(ClientProfileCatalog.LoadWarning, force: true);
            AddDebug(ClientProfileCatalog.LoadWarning);
        }
        Opened += (_, _) => RunGuarded("check for updates", () => CheckForUpdatesAsync(manual: false));
        Closing += MainWindow_Closing;
        Closed += (_, _) =>
        {
            announceClient.Dispose();
        };
    }

    private void Repository_Click(object? sender, RoutedEventArgs e) => OpenWebPage(RepositoryUrl);

    private void CreateIssue_Click(object? sender, RoutedEventArgs e) => OpenWebPage(NewIssueUrl);

    private void CheckForUpdates_Click(object? sender, RoutedEventArgs e) =>
        RunGuarded("check for updates", () => CheckForUpdatesAsync(manual: true));

    private void NetworkDiagnostics_Click(object? sender, RoutedEventArgs e) =>
        RunGuarded("open network diagnostics", ShowNetworkDiagnosticsAsync);

    private async Task ShowNetworkDiagnosticsAsync()
    {
        var window = new NetworkDiagnosticsWindow(
            torrent?.Trackers ?? [],
            AddressCombo.SelectedIndex > 0 ? AddressCombo.SelectedItem?.ToString() ?? string.Empty : string.Empty,
            settings.ToProxyOptions());
        await window.ShowDialog(this);
    }

    private void LatestRelease_Click(object? sender, RoutedEventArgs e) => OpenWebPage(availableReleaseUrl);

    private void Settings_Click(object? sender, RoutedEventArgs e) =>
        RunGuarded("open settings", ShowSettingsAsync);

    private async Task ShowSettingsAsync()
    {
        var window = new SettingsWindow(settings);
        CompleteSettings(await window.ShowDialog<bool>(this));
    }

    private void CompleteSettings(bool saved)
    {
        if (!saved)
        {
            // Client imports apply immediately, even when the other settings are cancelled.
            RefreshClients();
            return;
        }

        try
        {
            ApplicationSettingsStore.Save(settings);
            ApplySettings();
            AddActivity("Settings saved.");
            AddDebug("Settings saved.");
            StatusText.Text = "Settings saved";
        }
        catch (Exception exception)
        {
            StatusText.Text = "Could not save settings";
            AddActivity("ERROR " + exception.Message, force: true);
        }
    }

    private void RefreshClients()
    {
        if (ReferenceEquals(ClientCombo.ItemsSource, ClientProfileCatalog.All))
        {
            return;
        }

        string? selectedName = (ClientCombo.SelectedItem as ClientProfile)?.Name;
        decimal? peerCount = PeerCountBox.Value;
        ClientProfile? selected = ClientProfileCatalog.All.FirstOrDefault(profile => profile.Name == selectedName);
        ClientCombo.ItemsSource = ClientProfileCatalog.All;
        ClientCombo.SelectedItem = selected ?? ClientProfileCatalog.Default;
        if (selected is not null)
        {
            // Selecting a client resets the peer count: keep the user's value when the client did not change.
            PeerCountBox.Value = peerCount;
        }
    }

    private void ApplySettings()
    {
        ApplicationThemeManager.Apply(settings.ThemeMode);

        ClientCombo.ItemsSource = ClientProfileCatalog.All;
        ClientCombo.SelectedItem = ClientProfileCatalog.All.FirstOrDefault(
            profile => profile.Name == settings.DefaultProfileName) ?? ClientProfileCatalog.Default;
        var addresses = new List<string> { "Automatic (IPv4 / IPv6)" };
        addresses.AddRange(NetworkAddressCatalog.GetLocalAddresses());
        if (!string.IsNullOrWhiteSpace(settings.LocalAddress) && !addresses.Contains(settings.LocalAddress, StringComparer.Ordinal))
        {
            addresses.Add(settings.LocalAddress);
        }

        AddressCombo.ItemsSource = addresses;
        AddressCombo.SelectedItem = string.IsNullOrWhiteSpace(settings.LocalAddress)
            ? addresses[0]
            : settings.LocalAddress;
        LocalIpv4Box.Text = FormatLocalAddresses(addresses, AddressFamily.InterNetwork);
        LocalIpv6Box.Text = FormatLocalAddresses(addresses, AddressFamily.InterNetworkV6);
        PortBox.Value = settings.Port;
        PeerCountBox.Value = settings.PeerCount;
        UploadRateBox.Value = settings.UploadRateKib;
        DownloadRateBox.Value = settings.DownloadRateKib;
        IntervalBox.Value = settings.IntervalSeconds;
    }

    private void OpenTorrent_Click(object? sender, RoutedEventArgs e) =>
        RunGuarded("open a torrent", OpenTorrentAsync);

    private async Task OpenTorrentAsync()
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open torrent",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("BitTorrent metainfo") { Patterns = ["*.torrent"] }],
        });
        if (files.Count > 0)
        {
            await LoadTorrentAsync(files[0].Path.LocalPath);
        }
    }

    private async Task LoadTorrentAsync(string path)
    {
        try
        {
            TorrentDocument loadedTorrent = TorrentDocument.Load(path);
            if (sessionCancellation is not null)
            {
                await EndSessionAsync("Session stopped", "Session stopped before loading another torrent.");
            }

            torrent = loadedTorrent;
            activeTrackerIndex = 0;
            announceHistory.Clear();
            ApplyHistoryFilter();
            ResetTransferCounters();
            ResetSessionButton.IsEnabled = true;
            TorrentPathBox.Text = torrent.FilePath;
            TorrentNameText.Text = torrent.Name;
            TorrentSizeText.Text = FormatBytes(torrent.TotalSize);
            UpdateTrackerDisplay();
            InfoHashBox.Text = torrent.InfoHash;
            AddActivity($"Loaded {torrent.Name} ({torrent.FileCount} file(s), {FormatBytes(torrent.TotalSize)}).");
            AddDebug($"Torrent loaded: name={torrent.Name}; files={torrent.FileCount}; size_bytes={torrent.TotalSize}; info_hash={torrent.InfoHash}; tracker={torrent.Tracker}; tracker_tiers={torrent.TrackerTiers?.Count ?? 1}; trackers={torrent.Trackers.Count}");
            StatusText.Text = "Torrent loaded";
        }
        catch (Exception exception)
        {
            StatusText.Text = "Could not load torrent";
            AddActivity("ERROR " + exception.Message);
        }
    }

    private void ClientCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ClientCombo.SelectedItem is ClientProfile profile)
        {
            GenerateClientIdentity(profile);
        }
    }

    private void GenerateClientIdentity(ClientProfile profile)
    {
        UserAgentText.Text = profile.UserAgent;
        PeerCountBox.Value = profile.DefaultPeerCount;
        clientIdentity = profile.CreateIdentity();
        clientKeyGeneratedAt = DateTimeOffset.UtcNow;
        ClientKeyBox.Text = clientIdentity.Key;
        PeerIdBox.Text = clientIdentity.PeerId;
        AddDebug($"Client identity generated: client={profile.Name}; key={clientIdentity.Key}; peer_id={clientIdentity.PeerId}");
    }

    private void Start_Click(object? sender, RoutedEventArgs e) =>
        RunGuarded("start the session", StartSessionAsync);

    private async Task StartSessionAsync()
    {
        if (torrent is null || ClientCombo.SelectedItem is not ClientProfile || clientIdentity is null)
        {
            StatusText.Text = "Open a torrent first";
            AddActivity("A torrent file and client identity are required.");
            return;
        }

        sessionCancellation = new CancellationTokenSource();
        if (settings.RandomizeUpload)
        {
            UploadRateBox.Value = RateRandomizer.NextInteger(
                settings.MinimumUploadRateKib,
                settings.MaximumUploadRateKib);
        }
        if (settings.RandomizeDownload)
        {
            DownloadRateBox.Value = RateRandomizer.NextInteger(
                settings.MinimumDownloadRateKib,
                settings.MaximumDownloadRateKib);
        }

        ResetSessionButton.IsEnabled = true;
        sessionStarted = DateTimeOffset.UtcNow;
        clientKeyGeneratedAt = sessionStarted;
        counters.Start(torrent.TotalSize, CompletedBox.Value ?? 0, sessionStarted);
        UpdateTransferDisplay(sessionStarted);
        SetSessionActive(true);
        timer.Start();
        AddActivity("Session started.");
        if (settings.StopCondition != SessionStopCondition.Never)
        {
            AddActivity($"Automatic stop enabled: {DescribeStopCondition()}.");
        }

        AddDebug($"Session started: client={((ClientProfile)ClientCombo.SelectedItem).Name}; user_agent={((ClientProfile)ClientCombo.SelectedItem).UserAgent}; completion={CompletedBox.Value:0.##}; initial_completed_bytes={counters.InitialCompletedBytes}; upload_kib={UploadRateBox.Value:0}; download_kib={DownloadRateBox.Value:0}; port={PortBox.Value:0}; peers={PeerCountBox.Value:0}; info_hash={torrent.InfoHash}; key={clientIdentity.Key}; peer_id={clientIdentity.PeerId}");
        TrackerAnnounceResult? result = await SendAnnounceAsync("started", sessionCancellation.Token);
        await HandleTrackerRejectionAsync(result);
    }

    private void ManualUpdate_Click(object? sender, RoutedEventArgs e) =>
        RunGuarded("send a manual update", SendManualUpdateAsync);

    private async Task SendManualUpdateAsync()
    {
        if (sessionCancellation is null || announcing)
        {
            return;
        }

        UpdateTransferCounters(DateTimeOffset.UtcNow);
        AddActivity($"Sending manual update: uploaded {FormatBytes(counters.Uploaded)}, downloaded {FormatBytes(counters.Downloaded)}.");
        AddDebug($"Manual tracker update requested: uploaded={counters.Uploaded}; downloaded={counters.Downloaded}");
        TrackerAnnounceResult? result = await SendAnnounceAsync(NextEventName(), sessionCancellation.Token);
        await HandleTrackerRejectionAsync(result);
    }

    private void TrackerCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (updatingTrackerDisplay || torrent is null ||
            TrackerCombo.SelectedIndex < 0 || TrackerCombo.SelectedIndex >= torrent.Trackers.Count)
        {
            return;
        }

        activeTrackerIndex = TrackerCombo.SelectedIndex;
        UpdateTrackerDisplay();
        AddDebug($"Tracker selected manually: candidate={activeTrackerIndex + 1}/{torrent.Trackers.Count}; tracker={torrent.Trackers[activeTrackerIndex]}");
    }

    private void RetryTracker_Click(object? sender, RoutedEventArgs e) =>
        RunGuarded("retry the tracker", RetryTrackerAsync);

    private async Task RetryTrackerAsync()
    {
        if (sessionCancellation is null || announcing)
        {
            return;
        }

        UpdateTransferCounters(DateTimeOffset.UtcNow);
        AddActivity($"Retrying tracker candidate {activeTrackerIndex + 1}.");
        TrackerAnnounceResult? result = await SendAnnounceAsync(NextEventName(), sessionCancellation.Token);
        await HandleTrackerRejectionAsync(result);
    }

    private void ResetSession_Click(object? sender, RoutedEventArgs e) =>
        RunGuarded("reset the session", ResetSessionAsync);

    private async Task ResetSessionAsync()
    {
        if (sessionCancellation is not null)
        {
            await EndSessionAsync("Session reset", "Session stopped before reset.");
        }

        if (ClientCombo.SelectedItem is ClientProfile profile)
        {
            GenerateClientIdentity(profile);
        }

        ResetTransferCounters();
        ResetSessionButton.IsEnabled = torrent is not null;
        StatusText.Text = "Session reset";
        AddActivity("Session reset. Counters and client identity were regenerated.");
        AddDebug("Session reset.");
    }

    private void Stop_Click(object? sender, RoutedEventArgs e) =>
        RunGuarded("stop the session", () => EndSessionAsync("Stopped", "Session stopped."));

    private void StopActiveSession()
    {
        sessionGeneration++;
        announcing = false;
        timer.Stop();
        sessionCancellation?.Cancel();
        sessionCancellation?.Dispose();
        sessionCancellation = null;
        SetSessionActive(false);
        CountdownText.Text = "-";
        nextAnnounce = default;
    }

    private void SetSessionActive(bool active)
    {
        StartButton.IsEnabled = !active;
        StopButton.IsEnabled = active;
        ManualUpdateButton.IsEnabled = active && !announcing;
        ResetSessionButton.IsEnabled = torrent is not null && !announcing;
        OpenTorrentButton.IsEnabled = !active;
        SettingsButton.IsEnabled = !active;
        ClientCombo.IsEnabled = !active;
        TrackerCombo.IsEnabled = torrent is not null && !announcing;
        RetryTrackerButton.IsEnabled = active && !announcing;
        AddressCombo.IsEnabled = !active;
        PortBox.IsEnabled = !active;
        PeerCountBox.IsEnabled = !active;
        CompletedBox.IsEnabled = !active;
        IntervalBox.IsEnabled = !active;
    }

    private Task EndSessionAsync(string status, string activityMessage)
    {
        // Concurrent stop requests (button, automatic stop, tracker rejection, window close) share one shutdown.
        if (endingSession is { IsCompleted: false })
        {
            return endingSession;
        }

        if (sessionCancellation is null)
        {
            return Task.CompletedTask;
        }

        endingSession = EndSessionCoreAsync(sessionCancellation, status, activityMessage);
        return endingSession;
    }

    private async Task EndSessionCoreAsync(CancellationTokenSource cancellation, string status, string activityMessage)
    {
        timer.Stop();
        cancellation.Cancel();
        try
        {
            bool previousAnnounceFinished = await WaitForActiveAnnounceAsync();
            if (!previousAnnounceFinished)
            {
                sessionGeneration++;
                announcing = false;
            }

            using var stoppedTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            UpdateTransferCounters(DateTimeOffset.UtcNow);
            await SendAnnounceAsync("stopped", stoppedTimeout.Token);
        }
        finally
        {
            // Always release the session so the controls never stay locked after a failure.
            StopActiveSession();
        }

        StatusText.Text = status;
        AddActivity(activityMessage);
    }

    private async Task<bool> WaitForActiveAnnounceAsync()
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(2);
        while (announcing && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(25);
        }

        return !announcing;
    }

    private void ResetTransferCounters()
    {
        counters.Reset();
        CompletedBox.Value = 0;
        UploadedText.Text = FormatBytes(0);
        DownloadedText.Text = FormatBytes(0);
        CountdownText.Text = "-";
        RatioText.Text = "Ratio -";
        CompletionText.Text = "Completed 0%";
        ElapsedText.Text = "Elapsed 00:00:00";
        sessionStarted = default;
        nextAnnounce = default;
    }

    private void Timer_Tick(object? sender, EventArgs e) =>
        RunGuarded("update the session", TickSessionAsync);

    private async Task TickSessionAsync()
    {
        if (sessionCancellation is null)
        {
            timer.Stop();
            return;
        }

        int tickGeneration = sessionGeneration;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        bool completed = UpdateTransferCounters(now);
        if (completed && !counters.CompletionAttempted && !announcing && sessionCancellation is not null)
        {
            TrackerAnnounceResult? completionResult = await SendAnnounceAsync("completed", sessionCancellation.Token);
            if (await HandleTrackerRejectionAsync(completionResult) ||
                tickGeneration != sessionGeneration || sessionCancellation is null)
            {
                return;
            }
        }

        if (SessionStopEvaluator.ShouldStop(
            settings.StopCondition,
            settings.StopValue,
            now - sessionStarted,
            counters.Uploaded,
            counters.Downloaded))
        {
            await EndSessionAsync("Stopped automatically", $"Session stopped automatically: {DescribeStopCondition()}.");
            return;
        }

        TimeSpan remaining = nextAnnounce - now;
        CountdownText.Text = remaining > TimeSpan.Zero ? remaining.ToString(@"mm\:ss") : "now";
        if (remaining <= TimeSpan.Zero && !announcing && sessionCancellation is not null)
        {
            TrackerAnnounceResult? result = await SendAnnounceAsync(NextEventName(), sessionCancellation.Token);
            await HandleTrackerRejectionAsync(result);
        }
    }

    // A completed event that was missed or refused replaces the next regular update.
    private string NextEventName() =>
        counters.IsCompletionPending(torrent?.TotalSize) ? "completed" : string.Empty;

    private bool UpdateTransferCounters(DateTimeOffset now)
    {
        bool completed = counters.Advance(
            now,
            torrent?.TotalSize,
            UploadRateBox.Value ?? 0,
            DownloadRateBox.Value ?? 0,
            settings.PauseUploadWhenNoLeechers);
        UpdateTransferDisplay(now);
        return completed;
    }

    private void UpdateTransferDisplay(DateTimeOffset now)
    {
        UploadedText.Text = FormatBytes(counters.Uploaded);
        DownloadedText.Text = FormatBytes(counters.Downloaded);
        double completion = counters.CompletionPercent(torrent?.TotalSize);
        CompletedBox.Value = (decimal)completion;
        CompletionText.Text = $"Completed {completion:0.##}%";
        RatioText.Text = counters.Ratio is double ratio ? $"Ratio {ratio:0.###}" : "Ratio -";
        TimeSpan elapsed = sessionStarted == default ? TimeSpan.Zero : now - sessionStarted;
        ElapsedText.Text = $"Elapsed {FormatElapsed(elapsed)}";
    }

    private async Task<TrackerAnnounceResult?> SendAnnounceAsync(string eventName, CancellationToken cancellationToken)
    {
        if (torrent is null || ClientCombo.SelectedItem is not ClientProfile profile || clientIdentity is null || announcing)
        {
            return null;
        }

        int announceGeneration = sessionGeneration;
        announcing = true;
        ManualUpdateButton.IsEnabled = false;
        ResetSessionButton.IsEnabled = false;
        StatusText.Text = "Contacting tracker...";
        bool announcesCompletion = eventName == "completed";
        counters.CompletionAttempted |= announcesCompletion;
        try
        {
            RotateClientKeyIfRequired(profile);
            IReadOnlyList<string> trackers = torrent.Trackers;
            TorrentDocument document = torrent;
            ClientIdentity identity = clientIdentity;
            TrackerFailoverResult failover = await announceClient.AnnounceWithFailoverAsync(
                trackers,
                activeTrackerIndex,
                trackerUrl => new TrackerAnnounceOptions(
                    document,
                    profile,
                    counters.Uploaded,
                    counters.Downloaded,
                    Decimal.ToInt32(PortBox.Value ?? 6881),
                    Decimal.ToInt32(PeerCountBox.Value ?? 200),
                    eventName,
                    AddressCombo.SelectedIndex > 0 ? AddressCombo.SelectedItem?.ToString() ?? string.Empty : string.Empty,
                    settings.ToProxyOptions(),
                    identity,
                    GetRemainingBytes(),
                    trackerUrl),
                (options, trackerIndex) => AddDebug($"Announce sending: event={eventName}; tracker={options.TrackerUrl}; candidate={trackerIndex + 1}/{trackers.Count}; local_ip={options.LocalIp}; uploaded={options.Uploaded}; downloaded={options.Downloaded}; left={options.Left}"),
                attempt => RecordAttempt(eventName, attempt),
                cancellationToken);
            TrackerAnnounceResult result = failover.Result;
            if (failover.SuccessfulIndex is int successfulIndex)
            {
                if (activeTrackerIndex != successfulIndex)
                {
                    AddActivity($"Tracker failover selected candidate {successfulIndex + 1} of {trackers.Count}.");
                }

                activeTrackerIndex = successfulIndex;
                UpdateTrackerDisplay();
            }

            if (announceGeneration != sessionGeneration)
            {
                return null;
            }

            int interval = result.IntervalSeconds ?? Decimal.ToInt32(IntervalBox.Value ?? 1800);
            interval = Math.Max(30, interval);
            nextAnnounce = DateTimeOffset.UtcNow.AddSeconds(interval);
            AddDebug($"Tracker response: status={FormatOptional(result.HttpStatusCode)}; protocol={result.HttpVersion}; server={EmptyAsUnknown(result.Server)}; content_type={EmptyAsUnknown(result.ContentType)}; content_length={FormatOptional(result.ContentLength)}; latency_ms={result.ElapsedMilliseconds}; final_url={SensitiveDataRedactor.RedactUrl(result.FinalUrl)}");
            AddDebug($"Tracker statistics: complete={FormatOptional(result.Complete)}; incomplete={FormatOptional(result.Incomplete)}; ipv4_peers={FormatOptional(result.Ipv4Peers)}; ipv6_peers={FormatOptional(result.Ipv6Peers)}; interval={FormatOptional(result.IntervalSeconds)}; min_interval={FormatOptional(result.MinimumIntervalSeconds)}");
            if (result.IsSuccess)
            {
                counters.CompletionAnnounced |= announcesCompletion;
                UpdateLeecherState(result.Incomplete);
            }
            StatusText.Text = result.IsSuccess ? "Tracker accepted announce" : "Tracker rejected announce";
            AddActivity($"{(result.IsSuccess ? "OK" : "ERROR")} {result.Message} Next announce in {interval}s.");
            AddDebug($"Announce response: success={result.IsSuccess}; interval={interval}; message={result.Message}");
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A tracker timeout is also an OperationCanceledException; it falls through to the retry path below.
            if (announceGeneration == sessionGeneration)
            {
                StatusText.Text = "Cancelled";
            }

            return null;
        }
        catch (Exception exception)
        {
            if (announceGeneration != sessionGeneration)
            {
                return null;
            }

            int retry = Math.Max(30, Decimal.ToInt32(IntervalBox.Value ?? 1800));
            nextAnnounce = DateTimeOffset.UtcNow.AddSeconds(retry);
            StatusText.Text = "Tracker request failed";
            AddActivity("ERROR " + exception.Message);
            AddDebug($"Announce failed: type={exception.GetType().FullName}; message={exception.Message}; details={exception}");
            return null;
        }
        finally
        {
            if (announceGeneration == sessionGeneration)
            {
                announcing = false;
                ManualUpdateButton.IsEnabled = sessionCancellation is { IsCancellationRequested: false };
                ResetSessionButton.IsEnabled = torrent is not null && !announcing;
                TrackerCombo.IsEnabled = torrent is not null && !announcing;
                RetryTrackerButton.IsEnabled = sessionCancellation is { IsCancellationRequested: false } && !announcing;
            }
        }
    }

    private void RecordAttempt(string eventName, TrackerAttempt attempt)
    {
        string trackerUrl = attempt.Options.TrackerUrl ?? attempt.Options.Torrent.Tracker;
        int candidate = attempt.CandidateIndex + 1;
        if (attempt.Result is TrackerAnnounceResult result)
        {
            AddAnnounceHistory(eventName, trackerUrl, result, attempt.Attempt, candidate, attempt.CandidateCount);
            if (!result.IsSuccess)
            {
                AddDebug($"Tracker candidate rejected announce: candidate={candidate}/{attempt.CandidateCount}; message={result.Message}");
            }

            return;
        }

        Exception exception = attempt.Error!;
        AddAnnounceHistory(
            eventName, trackerUrl, exception, BuildDiagnosticRequest(attempt.Options),
            attempt.Attempt, candidate, attempt.CandidateCount);
        AddDebug($"Tracker candidate failed: candidate={candidate}/{attempt.CandidateCount}; type={exception.GetType().FullName}; message={exception.Message}");
    }

    private void RotateClientKeyIfRequired(ClientProfile profile)
    {
        if (profile.KeyRefreshMinutes <= 0 || clientIdentity is null ||
            DateTimeOffset.UtcNow - clientKeyGeneratedAt < TimeSpan.FromMinutes(profile.KeyRefreshMinutes))
        {
            return;
        }

        string key = profile.CreateIdentity().Key;
        clientIdentity = clientIdentity with { Key = key };
        clientKeyGeneratedAt = DateTimeOffset.UtcNow;
        ClientKeyBox.Text = key;
        AddDebug($"Client tracker key rotated: client={profile.Name}; key={key}");
    }

    private void UpdateLeecherState(int? leechers)
    {
        LeecherStateChange change = counters.UpdateLeechers(leechers, settings.PauseUploadWhenNoLeechers);
        if (change == LeecherStateChange.Unchanged)
        {
            return;
        }

        if (change == LeecherStateChange.UploadPaused)
        {
            AddActivity("Upload paused because the tracker reports no leechers.");
        }
        else if (change == LeecherStateChange.UploadResumed)
        {
            AddActivity($"Upload resumed because the tracker reports {leechers} leechers.");
        }

        bool isPaused = SessionUploadPolicy.IsPaused(settings.PauseUploadWhenNoLeechers, leechers);
        AddDebug($"Swarm state updated: leechers={leechers}; upload_paused={isPaused}");
    }

    private async Task<bool> HandleTrackerRejectionAsync(TrackerAnnounceResult? result)
    {
        if (result is not { IsSuccess: false } || !settings.StopOnTrackerFailure || sessionCancellation is null)
        {
            return false;
        }

        await EndSessionAsync("Stopped after tracker rejection", "Session stopped because the tracker rejected the announce.");
        return true;
    }

    private string DescribeStopCondition() => settings.StopCondition switch
    {
        SessionStopCondition.AfterDuration => $"after {settings.StopValue:0.##} seconds",
        SessionStopCondition.Uploaded => $"after uploading {settings.StopValue:0.##} MiB",
        SessionStopCondition.Downloaded => $"after downloading {settings.StopValue:0.##} MiB",
        SessionStopCondition.Ratio => $"after reaching ratio {settings.StopValue:0.##}",
        _ => "never",
    };

    private void MainWindow_Closing(object? sender, WindowClosingEventArgs e)
    {
        if (allowClose || sessionCancellation is null)
        {
            return;
        }

        e.Cancel = true;
        if (closingInProgress)
        {
            return;
        }

        closingInProgress = true;
        RunGuarded("stop the session before closing", CloseAfterSessionAsync);
    }

    private async Task CloseAfterSessionAsync()
    {
        try
        {
            await EndSessionAsync("Closing", "Session stopped before application exit.");
        }
        finally
        {
            // A failed stopped announce must never prevent the application from exiting.
            allowClose = true;
            Close();
        }
    }

    private async void RunGuarded(string operation, Func<Task> action) => await GuardAsync(operation, action);

    private async Task GuardAsync(string operation, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(operation, exception);
        }
    }

    private void ReportUnexpectedError(string operation, Exception exception)
    {
        StatusText.Text = "Unexpected error";
        AddActivity($"ERROR Could not {operation}: {exception.Message}", force: true);
        AddDebug($"Unexpected UI failure: operation={operation}; type={exception.GetType().FullName}; details={exception}");
    }

    private void AddActivity(string message, bool force = false)
    {
        if (!settings.EnableActivityLog && !force)
        {
            return;
        }

        activity.Insert(0, $"{DateTime.Now:HH:mm:ss}  {SensitiveDataRedactor.Redact(message)}");
        while (activity.Count > 200)
        {
            activity.RemoveAt(activity.Count - 1);
        }
    }

    private void AddDebug(string message)
    {
        if (!settings.EnableActivityLog && !settings.EnableDebugLog)
        {
            return;
        }

        string safeMessage = SensitiveDataRedactor.Redact(message);
        if (settings.EnableActivityLog)
        {
            activity.Insert(0, $"{DateTime.Now:HH:mm:ss}  DEBUG {safeMessage}");
            while (activity.Count > 200)
            {
                activity.RemoveAt(activity.Count - 1);
            }
        }

        if (!settings.EnableDebugLog)
        {
            return;
        }

        try
        {
            DebugLogStore.Append(safeMessage);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = "Could not write debug log";
        }
    }

    private void OpenDebugLog_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            string path = DebugLogStore.EnsureFile();
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            AddDebug("Opened debug log: " + path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            StatusText.Text = "Could not open debug log";
            AddActivity("ERROR " + exception.Message, force: true);
        }
    }

    private void CopyDiagnostics_Click(object? sender, RoutedEventArgs e) =>
        RunGuarded("copy diagnostics", CopyDiagnosticsAsync);

    private async Task CopyDiagnosticsAsync()
    {
        var report = new StringBuilder()
            .AppendLine("RatioForge diagnostics")
            .AppendLine($"Version: {currentVersion}")
            .AppendLine($"Generated (UTC): {DateTimeOffset.UtcNow:O}")
            .AppendLine($"OS: {RuntimeInformation.OSDescription}")
            .AppendLine($"Architecture: process={RuntimeInformation.ProcessArchitecture}; OS={RuntimeInformation.OSArchitecture}")
            .AppendLine($"Runtime: {RuntimeInformation.FrameworkDescription}")
            .AppendLine($"Theme: {settings.ThemeMode}")
            .AppendLine($"Activity log: {settings.EnableActivityLog}; debug log: {settings.EnableDebugLog}")
            .AppendLine($"Client: {(ClientCombo.SelectedItem as ClientProfile)?.Name ?? "none"}")
            .AppendLine(SensitiveDataRedactor.Redact($"Source address: {AddressCombo.SelectedItem ?? "Automatic (IPv4 / IPv6)"}"))
            .AppendLine($"Tracker: {SensitiveDataRedactor.RedactUrl(torrent is null || torrent.Trackers.Count == 0 ? null : torrent.Trackers[activeTrackerIndex])}")
            .AppendLine($"Tracker candidates: {torrent?.Trackers.Count ?? 0}")
            .AppendLine($"Session profile: {settings.SelectedSessionProfileName}")
            .AppendLine($"Session active: {sessionCancellation is not null}")
            .AppendLine($"Uploaded: {FormatBytes(counters.Uploaded)}; downloaded: {FormatBytes(counters.Downloaded)}")
            .AppendLine("Recent activity:");
        foreach (string entry in activity.Take(25))
        {
            report.AppendLine(SensitiveDataRedactor.RedactDiagnostic(entry, torrent?.Name));
        }

        report.AppendLine("Recent announces:");
        foreach (AnnounceHistoryRow entry in announceHistory.Take(15))
        {
            report.AppendLine($"{entry.Time} {entry.Event} {entry.Protocol} {entry.Status} {entry.Latency} {entry.Interval} {entry.Tracker} {SensitiveDataRedactor.Redact(entry.Result)}");
        }

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                throw new InvalidOperationException("Clipboard is unavailable.");
            }

            await clipboard.SetTextAsync(report.ToString());
            StatusText.Text = "Diagnostics copied";
            AddActivity("Diagnostics copied to clipboard.");
            AddDebug("Diagnostics copied to clipboard.");
        }
        catch (Exception exception)
        {
            StatusText.Text = "Could not copy diagnostics";
            AddActivity("ERROR " + exception.Message, force: true);
        }
    }

    private void ClearActivity_Click(object? sender, RoutedEventArgs e)
    {
        activity.Clear();
        announceHistory.Clear();
        ApplyHistoryFilter();
        AddActivity("Activity cleared.");
    }

    private void OpenWebPage(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            AddDebug("Opened web page: " + url);
        }
        catch (Exception exception)
        {
            StatusText.Text = "Could not open browser";
            AddActivity("ERROR " + exception.Message, force: true);
        }
    }

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (manual)
        {
            StatusText.Text = "Checking for updates...";
        }

        try
        {
            ReleaseUpdateResult result = await updateChecker.CheckAsync(currentVersion);
            availableUpdate = result;
            availableReleaseUrl = result.ReleaseUrl;
            AddDebug($"Update check: current={result.CurrentVersion}; latest={result.LatestVersion}; available={result.IsUpdateAvailable}");
            if (result.IsUpdateAvailable)
            {
                UpdateButton.Content = $"v{result.LatestVersion.ToString(3)} available";
                UpdateButton.IsVisible = true;
                StatusText.Text = "Update available";
                AddActivity($"Update v{result.LatestVersion.ToString(3)} is available.");
                if (manual)
                {
                    await ShowUpdateDialogAsync(
                        "Update available",
                        $"RatioForge v{result.LatestVersion.ToString(3)} is available. You are running v{currentVersion}.",
                        offerReleaseLink: true,
                        result.ReleaseNotes,
                        result.Package is not null && result.Checksum is not null);
                }
            }
            else if (manual)
            {
                StatusText.Text = "RatioForge is up to date";
                AddActivity($"Version {currentVersion} is up to date.");
                await ShowUpdateDialogAsync(
                    "RatioForge is up to date",
                    $"You are running the latest published version: v{currentVersion}.",
                    offerReleaseLink: false,
                    result.ReleaseNotes,
                    canDownload: false);
            }
        }
        catch (Exception exception)
        {
            AddDebug("Update check failed: " + exception.Message);
            if (manual)
            {
                StatusText.Text = "Could not check for updates";
                AddActivity("ERROR Could not check GitHub for the latest release.", force: true);
                await ShowUpdateDialogAsync(
                    "Update check failed",
                    "RatioForge could not contact GitHub. Check your connection and try again.",
                    offerReleaseLink: false,
                    string.Empty,
                    canDownload: false);
            }
        }
    }

    private async Task ShowUpdateDialogAsync(
        string title,
        string message,
        bool offerReleaseLink,
        string releaseNotes,
        bool canDownload)
    {
        var dialog = new UpdateCheckWindow(title, message, offerReleaseLink, releaseNotes, canDownload);
        UpdateDialogAction action = await dialog.ShowDialog<UpdateDialogAction>(this);
        if (action == UpdateDialogAction.OpenRelease)
        {
            OpenWebPage(availableReleaseUrl);
        }
        else if (action == UpdateDialogAction.Download)
        {
            await DownloadUpdateAsync();
        }
    }

    private async Task DownloadUpdateAsync()
    {
        if (availableUpdate is null)
        {
            return;
        }

        StatusText.Text = "Downloading update...";
        AddActivity("Downloading the platform-specific update package.");
        try
        {
            string path = await updateDownloader.DownloadAndVerifyAsync(availableUpdate, updateDirectory);
            StatusText.Text = "Update downloaded and verified";
            AddActivity($"Update downloaded and SHA256 verified: {Path.GetFileName(path)}.");
            AddDebug($"Verified update package: file={path}; version={availableUpdate.LatestVersion}");
            try
            {
                openFile(path);
            }
            catch (Exception exception)
            {
                // The package is valid and saved: only opening it failed.
                AddActivity($"Could not open {Path.GetFileName(path)}; open it from the Downloads folder.", force: true);
                AddDebug($"Update package not opened: type={exception.GetType().FullName}; message={exception.Message}");
            }
        }
        catch (Exception exception)
        {
            StatusText.Text = "Update download failed";
            AddActivity("ERROR " + exception.Message, force: true);
            AddDebug($"Update download failed: type={exception.GetType().FullName}; message={exception.Message}");
        }
    }

    private void AddAnnounceHistory(
        string eventName,
        string trackerUrl,
        TrackerAnnounceResult result,
        int attempt,
        int candidate,
        int candidateCount)
    {
        string protocol = new Uri(trackerUrl).Scheme.ToUpperInvariant();
        string status = result.HttpStatusCode?.ToString() ?? (result.IsSuccess ? "OK" : "Error");
        string diagnostic = $"attempt={attempt}; candidate={candidate}/{candidateCount}; http={FormatOptional(result.HttpStatusCode)}; " +
            $"transport={EmptyAsUnknown(result.HttpVersion)}; server={EmptyAsUnknown(result.Server)}; " +
            $"content_type={EmptyAsUnknown(result.ContentType)}; content_length={FormatOptional(result.ContentLength)}; " +
            $"complete={FormatOptional(result.Complete)}; incomplete={FormatOptional(result.Incomplete)}; " +
            $"ipv4_peers={FormatOptional(result.Ipv4Peers)}; ipv6_peers={FormatOptional(result.Ipv6Peers)}; " +
            $"min_interval={FormatOptional(result.MinimumIntervalSeconds)}";
        announceHistory.Insert(0, new AnnounceHistoryRow(
            DateTime.Now.ToString("HH:mm:ss"),
            string.IsNullOrWhiteSpace(eventName) ? "update" : eventName,
            SensitiveDataRedactor.RedactUrl(trackerUrl),
            protocol,
            status,
            $"{result.ElapsedMilliseconds} ms",
            result.IntervalSeconds is int interval ? $"{interval}s" : "-",
            SensitiveDataRedactor.Redact(result.Message),
            attempt,
            SensitiveDataRedactor.RedactUrl(result.RequestUrl),
            SensitiveDataRedactor.Redact(diagnostic),
            SensitiveDataRedactor.RedactUrl(result.FinalUrl)));
        TrimAnnounceHistory();
        ApplyHistoryFilter();
    }

    private void AddAnnounceHistory(
        string eventName,
        string trackerUrl,
        Exception exception,
        string request,
        int attempt,
        int candidate,
        int candidateCount)
    {
        string diagnostic = $"attempt={attempt}; candidate={candidate}/{candidateCount}; " +
            $"exception={exception.GetType().Name}; message={exception.Message}";
        announceHistory.Insert(0, new AnnounceHistoryRow(
            DateTime.Now.ToString("HH:mm:ss"),
            string.IsNullOrWhiteSpace(eventName) ? "update" : eventName,
            SensitiveDataRedactor.RedactUrl(trackerUrl),
            new Uri(trackerUrl).Scheme.ToUpperInvariant(),
            "Error",
            "-",
            "-",
            SensitiveDataRedactor.Redact(exception.Message),
            attempt,
            request,
            SensitiveDataRedactor.Redact(diagnostic),
            string.Empty));
        TrimAnnounceHistory();
        ApplyHistoryFilter();
    }

    private void TrimAnnounceHistory()
    {
        while (announceHistory.Count > 500)
        {
            announceHistory.RemoveAt(announceHistory.Count - 1);
        }
    }

    private void UpdateTrackerDisplay()
    {
        if (updatingTrackerDisplay)
        {
            return;
        }

        updatingTrackerDisplay = true;
        try
        {
            if (torrent is null || torrent.Trackers.Count == 0)
            {
                TrackerText.Text = "-";
                TrackerCombo.ItemsSource = null;
                TrackerCombo.IsEnabled = false;
                RetryTrackerButton.IsEnabled = false;
                return;
            }

            activeTrackerIndex = Math.Clamp(activeTrackerIndex, 0, torrent.Trackers.Count - 1);
            TrackerText.Text = torrent.Trackers.Count == 1
                ? torrent.Trackers[activeTrackerIndex]
                : $"{torrent.Trackers[activeTrackerIndex]} ({activeTrackerIndex + 1}/{torrent.Trackers.Count})";
            TrackerCombo.ItemsSource = torrent.Trackers.Select((tracker, index) =>
                $"{index + 1}. {SensitiveDataRedactor.RedactUrl(tracker)}").ToArray();
            TrackerCombo.SelectedIndex = activeTrackerIndex;
            TrackerCombo.IsEnabled = !announcing;
            RetryTrackerButton.IsEnabled = sessionCancellation is { IsCancellationRequested: false } && !announcing;
        }
        finally
        {
            updatingTrackerDisplay = false;
        }
    }

    private void HistoryFilter_SelectionChanged(object? sender, SelectionChangedEventArgs e) => ApplyHistoryFilter();

    private void ApplyHistoryFilter()
    {
        if (HistoryEventFilter is null || HistoryProtocolFilter is null || HistoryStatusFilter is null)
        {
            return;
        }

        var filter = new AnnounceHistoryFilter(
            SelectedFilterValue(HistoryEventFilter),
            SelectedFilterValue(HistoryProtocolFilter),
            SelectedFilterValue(HistoryStatusFilter));
        filteredAnnounceHistory.Clear();
        foreach (AnnounceHistoryRow entry in filter.Apply(announceHistory))
        {
            filteredAnnounceHistory.Add(entry);
        }
    }

    // Index 0 is the "All ..." entry of each filter.
    private static string SelectedFilterValue(ComboBox filter) =>
        filter.SelectedIndex > 0 ? filter.SelectedItem?.ToString() ?? string.Empty : string.Empty;

    private void AnnounceHistoryList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        AnnounceHistoryRow? selected = AnnounceHistoryList.SelectedItem as AnnounceHistoryRow;
        HistoryRequestBox.Text = selected?.Request ?? string.Empty;
        HistoryDiagnosticBox.Text = selected?.Diagnostic ?? string.Empty;
        CopyAnnounceButton.IsEnabled = !string.IsNullOrWhiteSpace(selected?.Request);
    }

    private void CopyAnnounce_Click(object? sender, RoutedEventArgs e) =>
        RunGuarded("copy the announce", CopyAnnounceAsync);

    private async Task CopyAnnounceAsync()
    {
        if (AnnounceHistoryList.SelectedItem is not AnnounceHistoryRow selected ||
            string.IsNullOrWhiteSpace(selected.Request))
        {
            return;
        }

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard
                ?? throw new InvalidOperationException("Clipboard is unavailable.");
            await clipboard.SetTextAsync(SensitiveDataRedactor.RedactUrl(selected.Request));
            StatusText.Text = "Anonymized announce copied";
            AddDebug($"Anonymized announce copied: attempt={selected.Attempt}; protocol={selected.Protocol}");
        }
        catch (Exception exception)
        {
            StatusText.Text = "Could not copy announce";
            AddActivity("ERROR " + exception.Message, force: true);
        }
    }

    private static string BuildDiagnosticRequest(TrackerAnnounceOptions options)
    {
        string trackerUrl = options.TrackerUrl ?? options.Torrent.Tracker;
        try
        {
            var uri = new Uri(trackerUrl, UriKind.Absolute);
            if (uri.Scheme is "http" or "https")
            {
                return SensitiveDataRedactor.RedactUrl(TrackerAnnounceClient.BuildHttpRequestUrl(options));
            }

            return SensitiveDataRedactor.RedactUrl(trackerUrl) +
                $" [event={EmptyAsUnknown(options.Event)}; uploaded={options.Uploaded}; downloaded={options.Downloaded}; left={FormatOptional(options.Left)}; numwant={(options.Event.Equals("stopped", StringComparison.OrdinalIgnoreCase) ? 0 : options.PeerCount)}]";
        }
        catch (Exception exception) when (exception is UriFormatException or FormatException or ArgumentException)
        {
            return SensitiveDataRedactor.RedactUrl(trackerUrl) + $" [request unavailable: {exception.Message}]";
        }
    }

    private void ExportHistoryCsv_Click(object? sender, RoutedEventArgs e) =>
        RunGuarded("export the announce history", () =>
            ExportHistoryAsync("CSV", "csv", AnnounceHistoryExporter.ToCsv(filteredAnnounceHistory)));

    private void ExportHistoryJson_Click(object? sender, RoutedEventArgs e) =>
        RunGuarded("export the announce history", () =>
            ExportHistoryAsync("JSON", "json", AnnounceHistoryExporter.ToJson(filteredAnnounceHistory)));

    private async Task ExportHistoryAsync(string label, string extension, string content)
    {
        IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = $"Export announce history as {label}",
            SuggestedFileName = $"ratioforge-announces-{DateTime.Now:yyyyMMdd-HHmmss}.{extension}",
            FileTypeChoices = [new FilePickerFileType(label) { Patterns = [$"*.{extension}"] }],
        });
        if (file is null)
        {
            return;
        }

        await using Stream stream = await file.OpenWriteAsync();
        stream.SetLength(0);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        await writer.WriteAsync(content);
        AddActivity($"Exported {filteredAnnounceHistory.Count} filtered announces as {label}.");
        AddDebug($"Announce history exported: format={extension}; entries={filteredAnnounceHistory.Count}; path={file.Path.LocalPath}");
    }

    private static string FormatLocalAddresses(IEnumerable<string> addresses, AddressFamily family)
    {
        string value = string.Join(", ", addresses.Where(address =>
            IPAddress.TryParse(address, out IPAddress? parsed) && parsed.AddressFamily == family));
        return string.IsNullOrEmpty(value) ? "Not available" : value;
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value:0.##} {units[unit]}";
    }

    private static string FormatElapsed(TimeSpan elapsed) =>
        $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";

    private static string FormatOptional<T>(T? value) where T : struct => value?.ToString() ?? "not-provided";

    private static string EmptyAsUnknown(string value) => string.IsNullOrWhiteSpace(value) ? "not-provided" : value;

    private long GetRemainingBytes() => counters.RemainingBytes(torrent?.TotalSize);

    private static string GetPlatformName() =>
        OperatingSystem.IsWindows() ? "Windows" :
        OperatingSystem.IsMacOS() ? "macOS" :
        OperatingSystem.IsLinux() ? "Linux" : "Desktop";

}

public sealed record AnnounceHistoryRow(
    string Time,
    string Event,
    string Tracker,
    string Protocol,
    string Status,
    string Latency,
    string Interval,
    string Result,
    int Attempt = 1,
    string Request = "",
    string Diagnostic = "",
    string FinalUrl = "");
