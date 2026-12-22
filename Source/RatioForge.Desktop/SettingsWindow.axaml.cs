namespace RatioForge.Desktop;

using System.Diagnostics;
using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

public partial class SettingsWindow : Window
{
    private const string AutomaticAddress = "Automatic (IPv4 / IPv6)";
    private static readonly StopConditionOption[] StopConditionOptions =
    [
        new(SessionStopCondition.Never, "Never", string.Empty),
        new(SessionStopCondition.AfterDuration, "After a duration", "Seconds"),
        new(SessionStopCondition.Uploaded, "After uploaded volume", "MiB"),
        new(SessionStopCondition.Downloaded, "After downloaded volume", "MiB"),
        new(SessionStopCondition.Ratio, "After reaching a ratio", "Ratio"),
    ];
    private readonly ApplicationSettings settings;
    private readonly ObservableCollection<SessionProfile> sessionProfiles;
    private readonly ObservableCollection<string> addresses;

    public SettingsWindow()
        : this(new ApplicationSettings())
    {
    }

    public SettingsWindow(ApplicationSettings settings)
    {
        InitializeComponent();
        this.settings = settings;
        sessionProfiles = new ObservableCollection<SessionProfile>(SessionProfileStore.Load());
        SessionProfilesList.ItemsSource = sessionProfiles;
        ThemeModeCombo.ItemsSource = Enum.GetValues<ApplicationThemeMode>();
        ThemeModeCombo.SelectedItem = settings.ThemeMode;
        ProfileCombo.ItemsSource = ClientProfileCatalog.All;
        SelectClient(settings.DefaultProfileName);
        addresses = [AutomaticAddress, .. NetworkAddressCatalog.GetLocalAddresses()];
        AddressCombo.ItemsSource = addresses;
        SelectAddress(settings.LocalAddress);
        PortBox.Value = settings.Port;
        PeerCountBox.Value = settings.PeerCount;
        UploadRateBox.Value = settings.UploadRateKib;
        DownloadRateBox.Value = settings.DownloadRateKib;
        IntervalBox.Value = settings.IntervalSeconds;
        ActivityLogCheck.IsChecked = settings.EnableActivityLog;
        DebugLogCheck.IsChecked = settings.EnableDebugLog;
        StopOnTrackerFailureCheck.IsChecked = settings.StopOnTrackerFailure;
        PauseUploadWhenNoLeechersCheck.IsChecked = settings.PauseUploadWhenNoLeechers;
        StopConditionCombo.ItemsSource = StopConditionOptions;
        StopConditionCombo.SelectedItem = StopConditionOptions.First(
            option => option.Condition == settings.StopCondition);
        StopValueBox.Value = settings.StopValue;
        DebugLogPathBox.Text = DebugLogStore.DefaultPath;
        ClientCatalogPathBox.Text = ClientProfileCatalog.UserCatalogPath;
        RandomUploadCheck.IsChecked = settings.RandomizeUpload;
        MinimumUploadBox.Value = settings.MinimumUploadRateKib;
        MaximumUploadBox.Value = settings.MaximumUploadRateKib;
        RandomDownloadCheck.IsChecked = settings.RandomizeDownload;
        MinimumDownloadBox.Value = settings.MinimumDownloadRateKib;
        MaximumDownloadBox.Value = settings.MaximumDownloadRateKib;
        ProxyModeCombo.ItemsSource = Enum.GetValues<TrackerProxyMode>();
        ProxyModeCombo.SelectedItem = settings.ProxyMode;
        ProxyHostBox.Text = settings.ProxyHost;
        ProxyPortBox.Value = settings.ProxyPort;
        ProxyUsernameBox.Text = settings.ProxyUsername;
        ProxyPasswordBox.Text = settings.ProxyPassword;
        UpdateProxyFields();
        UpdateStopConditionFields();
        MinimumUploadBox.ValueChanged += RandomBounds_ValueChanged;
        MaximumUploadBox.ValueChanged += RandomBounds_ValueChanged;
        MinimumDownloadBox.ValueChanged += RandomBounds_ValueChanged;
        MaximumDownloadBox.ValueChanged += RandomBounds_ValueChanged;
        ValidateRandomBounds();
        SessionProfilesList.SelectedItem = sessionProfiles.FirstOrDefault(profile =>
            profile.Name.Equals(settings.SelectedSessionProfileName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Selects a client, or the default one when a catalog import removed it.</summary>
    private void SelectClient(string name) =>
        ProfileCombo.SelectedItem = ClientProfileCatalog.All.FirstOrDefault(profile => profile.Name == name)
            ?? ClientProfileCatalog.Default;

    /// <summary>
    /// Selects a source address. One that is currently absent, such as a disconnected VPN, stays listed:
    /// falling back to automatic would silently announce from another address.
    /// </summary>
    private void SelectAddress(string address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            AddressCombo.SelectedItem = AutomaticAddress;
            return;
        }

        if (!addresses.Contains(address))
        {
            addresses.Add(address);
        }

        AddressCombo.SelectedItem = address;
    }

    private void ProxyModeCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateProxyFields();

    private void StopConditionCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        UpdateStopConditionFields();

    private void UpdateProxyFields()
    {
        bool enabled = ProxyModeCombo.SelectedItem is TrackerProxyMode.Http or TrackerProxyMode.Socks5;
        ProxyHostBox.IsEnabled = enabled;
        ProxyPortBox.IsEnabled = enabled;
        ProxyUsernameBox.IsEnabled = enabled;
        ProxyPasswordBox.IsEnabled = enabled;
    }

    private void UpdateStopConditionFields()
    {
        StopConditionOption? option = StopConditionCombo.SelectedItem as StopConditionOption;
        StopValueBox.IsEnabled = option?.Condition != SessionStopCondition.Never;
        StopValueLabel.Text = option?.Unit ?? string.Empty;
    }

    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        if (!ValidateRandomBounds())
        {
            return;
        }

        settings.ThemeMode = ThemeModeCombo.SelectedItem is ApplicationThemeMode themeMode
            ? themeMode
            : ApplicationThemeMode.System;
        settings.DefaultProfileName = (ProfileCombo.SelectedItem as ClientProfile)?.Name
            ?? ClientProfileCatalog.DefaultProfileName;
        settings.LocalAddress = AddressCombo.SelectedIndex > 0
            ? AddressCombo.SelectedItem?.ToString() ?? string.Empty
            : string.Empty;
        settings.Port = Decimal.ToInt32(PortBox.Value ?? 6881);
        settings.PeerCount = Decimal.ToInt32(PeerCountBox.Value ?? 200);
        settings.UploadRateKib = UploadRateBox.Value ?? 60;
        settings.DownloadRateKib = DownloadRateBox.Value ?? 30;
        settings.IntervalSeconds = Decimal.ToInt32(IntervalBox.Value ?? 1800);
        settings.EnableActivityLog = ActivityLogCheck.IsChecked == true;
        settings.EnableDebugLog = DebugLogCheck.IsChecked == true;
        settings.StopOnTrackerFailure = StopOnTrackerFailureCheck.IsChecked == true;
        settings.PauseUploadWhenNoLeechers = PauseUploadWhenNoLeechersCheck.IsChecked == true;
        settings.StopCondition = (StopConditionCombo.SelectedItem as StopConditionOption)?.Condition
            ?? SessionStopCondition.Never;
        settings.StopValue = StopValueBox.Value ?? 3600;
        settings.RandomizeUpload = RandomUploadCheck.IsChecked == true;
        settings.MinimumUploadRateKib = MinimumUploadBox.Value ?? 40;
        settings.MaximumUploadRateKib = MaximumUploadBox.Value ?? 80;
        settings.RandomizeDownload = RandomDownloadCheck.IsChecked == true;
        settings.MinimumDownloadRateKib = MinimumDownloadBox.Value ?? 20;
        settings.MaximumDownloadRateKib = MaximumDownloadBox.Value ?? 40;
        settings.ProxyMode = ProxyModeCombo.SelectedItem is TrackerProxyMode mode ? mode : TrackerProxyMode.None;
        settings.ProxyHost = ProxyHostBox.Text ?? string.Empty;
        settings.ProxyPort = Decimal.ToInt32(ProxyPortBox.Value ?? 8080);
        settings.ProxyUsername = ProxyUsernameBox.Text ?? string.Empty;
        settings.ProxyPassword = ProxyPasswordBox.Text ?? string.Empty;
        settings.SelectedSessionProfileName = (SessionProfilesList.SelectedItem as SessionProfile)?.Name ?? string.Empty;
        settings.Normalize();
        Close(true);
    }

    private void LoadProfile_Click(object? sender, RoutedEventArgs e)
    {
        if (SessionProfilesList.SelectedItem is not SessionProfile profile)
        {
            ShowValidation("Select a profile to load.");
            return;
        }

        var snapshot = new ApplicationSettings();
        try
        {
            profile.ApplyTo(snapshot);
        }
        catch (FormatException exception)
        {
            ShowValidation($"Could not load '{profile.Name}': {exception.Message}");
            return;
        }

        ApplySessionControls(snapshot);
        SessionProfileNameBox.Text = profile.Name;
        HideValidation();
    }

    private void SaveProfile_Click(object? sender, RoutedEventArgs e)
    {
        string name = SessionProfileNameBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            ShowValidation("Enter a profile name.");
            return;
        }

        if (!ValidateRandomBounds())
        {
            return;
        }

        SessionProfile profile = SessionProfile.FromSettings(name, CaptureSessionControls());
        SessionProfile? existing = sessionProfiles.FirstOrDefault(item =>
            item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (!TryStoreProfiles(sessionProfiles.Where(item => item != existing).Append(profile)))
        {
            return;
        }

        if (existing is not null)
        {
            sessionProfiles[sessionProfiles.IndexOf(existing)] = profile;
        }
        else
        {
            sessionProfiles.Add(profile);
        }

        SessionProfilesList.SelectedItem = profile;
        HideValidation();
    }

    private void DeleteProfile_Click(object? sender, RoutedEventArgs e)
    {
        if (SessionProfilesList.SelectedItem is not SessionProfile profile)
        {
            ShowValidation("Select a profile to delete.");
            return;
        }

        if (!TryStoreProfiles(sessionProfiles.Where(item => item != profile)))
        {
            return;
        }

        sessionProfiles.Remove(profile);
        SessionProfileNameBox.Text = string.Empty;
        HideValidation();
    }

    /// <summary>Writes the profiles before the list changes, so that it never shows something that was not stored.</summary>
    private bool TryStoreProfiles(IEnumerable<SessionProfile> profiles)
    {
        try
        {
            SessionProfileStore.Save(profiles);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException)
        {
            ShowValidation("Could not save session profiles: " + exception.Message);
            return false;
        }
    }

    private void ImportSessionProfiles_Click(object? sender, RoutedEventArgs e) =>
        RunGuarded("import session profiles", ImportSessionProfilesAsync);

    private async Task ImportSessionProfilesAsync()
    {
        IStorageFile? file = await PickJsonFileAsync("Import session profiles");
        if (file is not null)
        {
            ImportSessionProfiles(file.Path.LocalPath);
        }
    }

    private void ImportSessionProfiles(string path)
    {
        try
        {
            IReadOnlyList<SessionProfile> imported = SessionProfileStore.Import(path);
            IReadOnlyList<SessionProfile> merged = SessionProfileStore.Merge(sessionProfiles, imported);
            if (!TryStoreProfiles(merged))
            {
                return;
            }

            sessionProfiles.Clear();
            foreach (SessionProfile profile in merged)
            {
                sessionProfiles.Add(profile);
            }

            ShowNotice($"Imported {imported.Count} session profile(s). Existing names were replaced.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            ShowValidation("Could not import session profiles: " + exception.Message);
        }
    }

    private void ExportSessionProfiles_Click(object? sender, RoutedEventArgs e) =>
        RunGuarded("export session profiles", ExportSessionProfilesAsync);

    private async Task ExportSessionProfilesAsync()
    {
        IStorageFile? file = await SaveJsonFileAsync("Export session profiles", "ratioforge-session-profiles.json");
        if (file is not null)
        {
            ExportSessionProfiles(file.Path.LocalPath);
        }
    }

    private void ExportSessionProfiles(string path)
    {
        try
        {
            SessionProfileStore.Export(sessionProfiles, path);
            ShowNotice($"Exported {sessionProfiles.Count} session profile(s). Proxy passwords are never included.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowValidation("Could not export session profiles: " + exception.Message);
        }
    }

    private void ImportClientProfiles_Click(object? sender, RoutedEventArgs e) =>
        RunGuarded("import client profiles", ImportClientProfilesAsync);

    private async Task ImportClientProfilesAsync()
    {
        IStorageFile? file = await PickJsonFileAsync("Import client profiles");
        if (file is not null)
        {
            ImportClientProfiles(file.Path.LocalPath);
        }
    }

    private void ImportClientProfiles(string path)
    {
        try
        {
            string selectedName = (ProfileCombo.SelectedItem as ClientProfile)?.Name ?? settings.DefaultProfileName;
            int imported = ClientProfileCatalog.Import(path);
            ProfileCombo.ItemsSource = ClientProfileCatalog.All;
            SelectClient(selectedName);
            ClientCatalogPathBox.Text = ClientProfileCatalog.UserCatalogPath;
            ShowNotice($"Imported {imported} client profile(s) into the application-data catalog.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            ShowValidation("Could not import client profiles: " + exception.Message);
        }
    }

    private void ExportClientProfiles_Click(object? sender, RoutedEventArgs e) =>
        RunGuarded("export client profiles", ExportClientProfilesAsync);

    private async Task ExportClientProfilesAsync()
    {
        IStorageFile? file = await SaveJsonFileAsync("Export client profiles", "ratioforge-client-profiles.json");
        if (file is not null)
        {
            ExportClientProfiles(file.Path.LocalPath);
        }
    }

    private void ExportClientProfiles(string path)
    {
        try
        {
            ClientProfileCatalog.Export(path);
            ShowNotice($"Exported {ClientProfileCatalog.Definitions.Count} data-driven client profile(s).");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowValidation("Could not export client profiles: " + exception.Message);
        }
    }

    private async void RunGuarded(string operation, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception exception)
        {
            ShowValidation($"Could not {operation}: {SensitiveDataRedactor.Redact(exception.Message)}");
        }
    }

    private async Task<IStorageFile?> PickJsonFileAsync(string title)
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [JsonFileType()],
        });
        return files.FirstOrDefault();
    }

    private async Task<IStorageFile?> SaveJsonFileAsync(string title, string suggestedName) =>
        await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            FileTypeChoices = [JsonFileType()],
        });

    private static FilePickerFileType JsonFileType() => new("JSON") { Patterns = ["*.json"] };

    private ApplicationSettings CaptureSessionControls()
    {
        var snapshot = new ApplicationSettings
        {
            DefaultProfileName = (ProfileCombo.SelectedItem as ClientProfile)?.Name ?? ClientProfileCatalog.DefaultProfileName,
            LocalAddress = AddressCombo.SelectedIndex > 0 ? AddressCombo.SelectedItem?.ToString() ?? string.Empty : string.Empty,
            Port = Decimal.ToInt32(PortBox.Value ?? 6881),
            PeerCount = Decimal.ToInt32(PeerCountBox.Value ?? 200),
            UploadRateKib = UploadRateBox.Value ?? 60,
            DownloadRateKib = DownloadRateBox.Value ?? 30,
            IntervalSeconds = Decimal.ToInt32(IntervalBox.Value ?? 1800),
            RandomizeUpload = RandomUploadCheck.IsChecked == true,
            MinimumUploadRateKib = MinimumUploadBox.Value ?? 40,
            MaximumUploadRateKib = MaximumUploadBox.Value ?? 80,
            RandomizeDownload = RandomDownloadCheck.IsChecked == true,
            MinimumDownloadRateKib = MinimumDownloadBox.Value ?? 20,
            MaximumDownloadRateKib = MaximumDownloadBox.Value ?? 40,
            ProxyMode = ProxyModeCombo.SelectedItem is TrackerProxyMode mode ? mode : TrackerProxyMode.None,
            ProxyHost = ProxyHostBox.Text ?? string.Empty,
            ProxyPort = Decimal.ToInt32(ProxyPortBox.Value ?? 8080),
            ProxyUsername = ProxyUsernameBox.Text ?? string.Empty,
            PauseUploadWhenNoLeechers = PauseUploadWhenNoLeechersCheck.IsChecked == true,
        };
        snapshot.Normalize();
        return snapshot;
    }

    private void ApplySessionControls(ApplicationSettings source)
    {
        SelectClient(source.DefaultProfileName);
        SelectAddress(source.LocalAddress);
        PortBox.Value = source.Port;
        PeerCountBox.Value = source.PeerCount;
        UploadRateBox.Value = source.UploadRateKib;
        DownloadRateBox.Value = source.DownloadRateKib;
        IntervalBox.Value = source.IntervalSeconds;
        RandomUploadCheck.IsChecked = source.RandomizeUpload;
        MinimumUploadBox.Value = source.MinimumUploadRateKib;
        MaximumUploadBox.Value = source.MaximumUploadRateKib;
        RandomDownloadCheck.IsChecked = source.RandomizeDownload;
        MinimumDownloadBox.Value = source.MinimumDownloadRateKib;
        MaximumDownloadBox.Value = source.MaximumDownloadRateKib;
        ProxyModeCombo.SelectedItem = source.ProxyMode;
        ProxyHostBox.Text = source.ProxyHost;
        ProxyPortBox.Value = source.ProxyPort;
        ProxyUsernameBox.Text = source.ProxyUsername;
        ProxyPasswordBox.Text = string.Empty;
        PauseUploadWhenNoLeechersCheck.IsChecked = source.PauseUploadWhenNoLeechers;
        UpdateProxyFields();
    }

    private void ShowValidation(string message)
    {
        NoticeText.IsVisible = false;
        ValidationText.Text = message;
        ValidationText.IsVisible = true;
    }

    private void HideValidation()
    {
        ValidationText.Text = string.Empty;
        ValidationText.IsVisible = false;
        NoticeText.Text = string.Empty;
        NoticeText.IsVisible = false;
    }

    private void ShowNotice(string message)
    {
        ValidationText.IsVisible = false;
        NoticeText.Text = message;
        NoticeText.IsVisible = true;
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);

    private void ResetDefaults_Click(object? sender, RoutedEventArgs e)
    {
        var defaults = new ApplicationSettings();
        ThemeModeCombo.SelectedItem = defaults.ThemeMode;
        ProfileCombo.SelectedItem = ClientProfileCatalog.Default;
        AddressCombo.SelectedItem = AutomaticAddress;
        PortBox.Value = defaults.Port;
        PeerCountBox.Value = defaults.PeerCount;
        UploadRateBox.Value = defaults.UploadRateKib;
        DownloadRateBox.Value = defaults.DownloadRateKib;
        IntervalBox.Value = defaults.IntervalSeconds;
        ActivityLogCheck.IsChecked = defaults.EnableActivityLog;
        DebugLogCheck.IsChecked = defaults.EnableDebugLog;
        StopOnTrackerFailureCheck.IsChecked = defaults.StopOnTrackerFailure;
        PauseUploadWhenNoLeechersCheck.IsChecked = defaults.PauseUploadWhenNoLeechers;
        StopConditionCombo.SelectedItem = StopConditionOptions.First(
            option => option.Condition == defaults.StopCondition);
        StopValueBox.Value = defaults.StopValue;
        RandomUploadCheck.IsChecked = defaults.RandomizeUpload;
        MinimumUploadBox.Value = defaults.MinimumUploadRateKib;
        MaximumUploadBox.Value = defaults.MaximumUploadRateKib;
        RandomDownloadCheck.IsChecked = defaults.RandomizeDownload;
        MinimumDownloadBox.Value = defaults.MinimumDownloadRateKib;
        MaximumDownloadBox.Value = defaults.MaximumDownloadRateKib;
        ProxyModeCombo.SelectedItem = defaults.ProxyMode;
        ProxyHostBox.Text = defaults.ProxyHost;
        ProxyPortBox.Value = defaults.ProxyPort;
        ProxyUsernameBox.Text = defaults.ProxyUsername;
        ProxyPasswordBox.Text = string.Empty;
        SessionProfilesList.SelectedItem = null;
        SessionProfileNameBox.Text = string.Empty;
        UpdateProxyFields();
        UpdateStopConditionFields();
        ValidateRandomBounds();
    }

    private void RandomBounds_ValueChanged(object? sender, NumericUpDownValueChangedEventArgs e) =>
        ValidateRandomBounds();

    private bool ValidateRandomBounds()
    {
        bool uploadValid = (MinimumUploadBox.Value ?? 0) <= (MaximumUploadBox.Value ?? 0);
        bool downloadValid = (MinimumDownloadBox.Value ?? 0) <= (MaximumDownloadBox.Value ?? 0);
        ValidationText.Text = !uploadValid && !downloadValid
            ? "Upload and download minimums must not exceed their maximums."
            : !uploadValid
                ? "Upload minimum must not exceed its maximum."
                : !downloadValid
                    ? "Download minimum must not exceed its maximum."
                    : string.Empty;
        ValidationText.IsVisible = !uploadValid || !downloadValid;
        SaveButton.IsEnabled = uploadValid && downloadValid;
        return uploadValid && downloadValid;
    }

    private void OpenDebugLog_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            string path = DebugLogStore.EnsureFile();
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            ValidationText.Text = "Could not open the debug log: " + exception.Message;
            ValidationText.IsVisible = true;
        }
    }

    private sealed record StopConditionOption(
        SessionStopCondition Condition,
        string Label,
        string Unit)
    {
        public override string ToString() => Label;
    }
}
