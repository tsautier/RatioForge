namespace RatioForge.Desktop.Tests;

using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using NUnit.Framework;

/// <summary>Drives the settings window through its controls, with application data redirected to a temporary directory.</summary>
[NonParallelizable]
public sealed class SettingsWindowTests
{
    private const string AbsentAddress = "203.0.113.7";

    private static readonly PropertyInfo[] Properties = typeof(ApplicationSettings).GetProperties();

    [SetUp]
    [TearDown]
    public void ClearApplicationData()
    {
        Assert.That(ApplicationDataDirectory.Current, Does.StartWith(Path.GetTempPath()), "Tests must not touch user files.");
        if (Directory.Exists(ApplicationDataDirectory.Current))
        {
            Directory.Delete(ApplicationDataDirectory.Current, recursive: true);
        }

        ClientProfileCatalog.Reload();
    }

    [AvaloniaTest]
    public void SaveShouldKeepEveryDisplayedSetting()
    {
        ApplicationSettings displayed = CustomSettings();
        SessionProfileStore.Save([SessionProfile.FromSettings("Night", new ApplicationSettings())]);
        displayed.SelectedSessionProfileName = "Night";
        AssertEverySettingDiffersFromDefaults(displayed);
        var window = new SettingsWindow(displayed);

        // Save into fresh settings, so that a control that is not read back is noticed.
        var saved = new ApplicationSettings();
        typeof(SettingsWindow).GetField("settings", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, saved);
        Click(window, "Save settings");

        AssertSameSettings(saved, displayed);
    }

    [AvaloniaTest]
    public void DefaultsShouldResetEverySettingOnceSaved()
    {
        ApplicationSettings settings = CustomSettings();
        var window = new SettingsWindow(settings);

        Click(window, "Defaults");
        Click(window, "Save settings");

        AssertSameSettings(settings, new ApplicationSettings());
    }

    [AvaloniaTest]
    [TestCase("Save settings", true, 7000)]
    [TestCase("Cancel", false, 6881)]
    public async Task ClosingButtonShouldDecideWhetherEditsAreKept(string button, bool expectedResult, int expectedPort)
    {
        var settings = new ApplicationSettings();
        var owner = new Window();
        owner.Show();
        var window = new SettingsWindow(settings);
        Task<bool> dialog = window.ShowDialog<bool>(owner);

        Find<NumericUpDown>(window, "PortBox").Value = 7000;
        Click(window, button);

        Assert.That(await dialog, Is.EqualTo(expectedResult));
        Assert.That(settings.Port, Is.EqualTo(expectedPort));
        owner.Close();
    }

    [AvaloniaTest]
    [TestCase(TrackerProxyMode.None, false)]
    [TestCase(TrackerProxyMode.System, false)]
    [TestCase(TrackerProxyMode.Http, true)]
    [TestCase(TrackerProxyMode.Socks5, true)]
    public void ProxyFieldsShouldFollowTheProxyMode(TrackerProxyMode mode, bool enabled)
    {
        var window = new SettingsWindow(new ApplicationSettings());

        Find<ComboBox>(window, "ProxyModeCombo").SelectedItem = mode;

        Assert.That(
            new[] { "ProxyHostBox", "ProxyPortBox", "ProxyUsernameBox", "ProxyPasswordBox" }
                .Select(name => window.FindControl<Control>(name)!.IsEnabled),
            Is.All.EqualTo(enabled));
    }

    [AvaloniaTest]
    public void StopValueShouldShowTheUnitOfTheSelectedCondition()
    {
        var window = new SettingsWindow(new ApplicationSettings());
        var units = new List<string?>();

        for (int index = 0; index < Enum.GetValues<SessionStopCondition>().Length; index++)
        {
            Find<ComboBox>(window, "StopConditionCombo").SelectedIndex = index;
            units.Add(Find<TextBlock>(window, "StopValueLabel").Text);
        }

        Assert.That(units, Is.EqualTo(new[] { "", "Seconds", "MiB", "MiB", "Ratio" }));
        Assert.That(Find<NumericUpDown>(window, "StopValueBox").IsEnabled, Is.True);
    }

    [AvaloniaTest]
    public void SessionProfileShouldBeReusableFromAnotherWindow()
    {
        var first = new SettingsWindow(CustomSettings());
        SaveProfile(first, " Seedbox ");
        var target = new ApplicationSettings();
        var second = new SettingsWindow(target);

        SelectProfile(second, "Seedbox");
        Click(second, "Load selected");
        Click(second, "Save settings");

        var expected = new ApplicationSettings();
        SessionProfile.FromSettings("Seedbox", CustomSettings()).ApplyTo(expected);
        AssertSameSettings(target, expected);
        Assert.That(File.ReadAllText(SessionProfileStore.DefaultPath), Does.Not.Contain("proxy-secret"));
    }

    [AvaloniaTest]
    public void SessionProfileShouldBeReplacedThenDeleted()
    {
        var window = new SettingsWindow(new ApplicationSettings());
        SaveProfile(window, "Home");
        Find<NumericUpDown>(window, "PortBox").Value = 7001;
        SaveProfile(window, "HOME");

        Assert.That(SessionProfileStore.Load().Single(), Has.Property("Name").EqualTo("HOME").And.Property("Port").EqualTo(7001));

        Click(window, "Delete");

        Assert.That(SessionProfileStore.Load(), Is.Empty);
        Assert.That(Find<ListBox>(window, "SessionProfilesList").ItemCount, Is.Zero);
    }

    [AvaloniaTest]
    [TestCase("Load selected", "Select a profile to load.")]
    [TestCase("Save current as", "Enter a profile name.")]
    [TestCase("Delete", "Select a profile to delete.")]
    public void ProfileActionShouldExplainWhatIsMissing(string button, string message)
    {
        var window = new SettingsWindow(new ApplicationSettings());

        Click(window, button);

        Assert.That(ValidationMessage(window), Is.EqualTo(message));
    }

    [AvaloniaTest]
    public void ProfileWithAnAbsentAddressShouldNotSilentlyUseAnotherOne()
    {
        SessionProfileStore.Save([SessionProfile.FromSettings("VPN", new ApplicationSettings { LocalAddress = AbsentAddress })]);
        var settings = new ApplicationSettings();
        var window = new SettingsWindow(settings);

        SelectProfile(window, "VPN");
        Click(window, "Load selected");
        Click(window, "Save settings");

        Assert.That(settings.LocalAddress, Is.EqualTo(AbsentAddress));
    }

    [AvaloniaTest]
    public void ProfileWithAnInvalidAddressShouldBeReported()
    {
        SessionProfileStore.Save([SessionProfile.FromSettings("Edited", new ApplicationSettings { LocalAddress = AbsentAddress })]);
        File.WriteAllText(
            SessionProfileStore.DefaultPath,
            File.ReadAllText(SessionProfileStore.DefaultPath).Replace(AbsentAddress, "not-an-address", StringComparison.Ordinal));
        var window = new SettingsWindow(new ApplicationSettings());

        SelectProfile(window, "Edited");

        Assert.That(() => Click(window, "Load selected"), Throws.Nothing);
        Assert.That(ValidationMessage(window), Does.Contain("not-an-address"));
    }

    [AvaloniaTest]
    [TestCase("Save current as")]
    [TestCase("Delete")]
    public void ProfileThatCannotBeWrittenShouldBeReported(string button)
    {
        SessionProfileStore.Save([SessionProfile.FromSettings("Home", new ApplicationSettings())]);
        var window = new SettingsWindow(new ApplicationSettings());
        SelectProfile(window, "Home");
        Find<TextBox>(window, "SessionProfileNameBox").Text = "Other";
        File.Delete(SessionProfileStore.DefaultPath);
        Directory.CreateDirectory(SessionProfileStore.DefaultPath);

        Assert.That(() => Click(window, button), Throws.Nothing);
        Assert.That(ValidationMessage(window), Does.StartWith("Could not save session profiles"));
        Assert.That(
            Find<ListBox>(window, "SessionProfilesList").Items.Cast<SessionProfile>().Select(profile => profile.Name),
            Is.EqualTo(new[] { "Home" }), "The list must match what is stored.");
    }

    [AvaloniaTest]
    public void SessionProfilesShouldSurviveExportAndImport()
    {
        string file = Path.Combine(ApplicationDataDirectory.Current, "exchange", "sessions.json");
        var window = new SettingsWindow(CustomSettings());
        SaveProfile(window, "Seedbox");

        Invoke(window, "ExportSessionProfiles", file);
        Assert.That(Notice(window), Does.StartWith("Exported 1 session profile(s)."));
        Assert.That(File.ReadAllText(file), Does.Not.Contain("proxy-secret"));

        Click(window, "Delete");
        SaveProfile(window, "Kept");
        Invoke(window, "ImportSessionProfiles", file);

        Assert.That(Notice(window), Does.StartWith("Imported 1 session profile(s)."));
        Assert.That(SessionProfileStore.Load().Select(profile => profile.Name), Is.EqualTo(new[] { "Kept", "Seedbox" }));
    }

    [AvaloniaTest]
    [TestCase("ImportSessionProfiles", "Could not import session profiles")]
    [TestCase("ImportClientProfiles", "Could not import client profiles")]
    public void MalformedImportShouldBeReportedAndChangeNothing(string import, string message)
    {
        string file = Path.Combine(ApplicationDataDirectory.Current, "broken.json");
        var window = new SettingsWindow(new ApplicationSettings());
        SaveProfile(window, "Home");
        int clients = ClientProfileCatalog.All.Count;
        File.WriteAllText(file, "{ broken");

        Invoke(window, import, file);

        Assert.Multiple(() =>
        {
            Assert.That(ValidationMessage(window), Does.StartWith(message));
            Assert.That(SessionProfileStore.Load().Single().Name, Is.EqualTo("Home"));
            Assert.That(ClientProfileCatalog.All, Has.Count.EqualTo(clients));
            Assert.That(File.Exists(ClientProfileCatalog.UserCatalogPath), Is.False);
        });
    }

    [AvaloniaTest]
    public void ClientProfilesShouldBeEditableThroughExportAndImport()
    {
        string file = Path.Combine(ApplicationDataDirectory.Current, "clients-edited.json");
        var window = new SettingsWindow(new ApplicationSettings());
        int count = ClientProfileCatalog.All.Count;
        Invoke(window, "ExportClientProfiles", file);
        Assert.That(Notice(window), Does.StartWith($"Exported {count} "));

        File.WriteAllText(file, File.ReadAllText(file).Replace("BitTyrant 1.1", "My client", StringComparison.Ordinal));
        Invoke(window, "ImportClientProfiles", file);

        ComboBox combo = Find<ComboBox>(window, "ProfileCombo");
        Assert.Multiple(() =>
        {
            Assert.That(Notice(window), Does.StartWith($"Imported {count} "));
            Assert.That(combo.Items.Cast<ClientProfile>().Select(profile => profile.Name), Does.Contain("My client"));
            Assert.That(combo.SelectedItem?.ToString(), Is.EqualTo(ClientProfileCatalog.DefaultProfileName));
        });

        combo.SelectedItem = ClientProfileCatalog.All.Single(profile => profile.Name == "My client");
        SaveProfile(window, "Custom");
        Assert.That(SessionProfileStore.Load().Single().ClientProfileName, Is.EqualTo("My client"));
    }

    [AvaloniaTest]
    [TestCase("Transmission 3.00", "Transmission 3.00", 33)]
    [TestCase("Client A", ClientProfileCatalog.DefaultProfileName, 200)]
    public void ImportedClientsShouldReachTheMainWindowEvenWhenSettingsAreCancelled(
        string selected, string expected, int expectedPeers)
    {
        ImportSingleClient("Client A");
        var main = new MainWindow();
        ComboBox clients = Find<ComboBox>(main, "ClientCombo");
        clients.SelectedItem = clients.Items.Cast<ClientProfile>().Single(profile => profile.Name == selected);
        Find<NumericUpDown>(main, "PeerCountBox").Value = 33;
        string? identity = Find<TextBox>(main, "PeerIdBox").Text;

        CompleteSettings(main, saved: false);
        Assert.That(Find<TextBox>(main, "PeerIdBox").Text, Is.EqualTo(identity), "Nothing was imported since the window opened.");

        ImportSingleClient("Client B");
        CompleteSettings(main, saved: false);

        Assert.Multiple(() =>
        {
            Assert.That(
                clients.Items.Cast<ClientProfile>().Select(profile => profile.Name),
                Does.Contain("Client B").And.Not.Contain("Client A"));
            Assert.That(clients.SelectedItem?.ToString(), Is.EqualTo(expected));
            Assert.That(Find<NumericUpDown>(main, "PeerCountBox").Value, Is.EqualTo(expectedPeers));
        });
    }

    [AvaloniaTest]
    public void SettingsShouldOpenWhenTheirClientIsNoLongerInTheCatalog()
    {
        var settings = new ApplicationSettings { DefaultProfileName = "Removed client" };
        SettingsWindow? window = null;

        Assert.That(() => window = new SettingsWindow(settings), Throws.Nothing);
        Assert.That(
            Find<ComboBox>(window!, "ProfileCombo").SelectedItem?.ToString(),
            Is.EqualTo(ClientProfileCatalog.DefaultProfileName));
    }

    private static ApplicationSettings CustomSettings() => new()
    {
        ThemeMode = ApplicationThemeMode.Light,
        DefaultProfileName = "Transmission 3.00",
        LocalAddress = AbsentAddress,
        Port = 50000,
        PeerCount = 80,
        UploadRateKib = 250,
        DownloadRateKib = 125,
        IntervalSeconds = 900,
        RandomizeUpload = true,
        MinimumUploadRateKib = 100,
        MaximumUploadRateKib = 300,
        RandomizeDownload = true,
        MinimumDownloadRateKib = 50,
        MaximumDownloadRateKib = 150,
        EnableActivityLog = false,
        EnableDebugLog = true,
        StopOnTrackerFailure = false,
        PauseUploadWhenNoLeechers = false,
        StopCondition = SessionStopCondition.Ratio,
        StopValue = 2.5m,
        ProxyMode = TrackerProxyMode.Socks5,
        ProxyHost = "proxy.example",
        ProxyPort = 1080,
        ProxyUsername = "operator",
        ProxyPassword = "proxy-secret",
    };

    private static void AssertEverySettingDiffersFromDefaults(ApplicationSettings settings)
    {
        var defaults = new ApplicationSettings();
        foreach (PropertyInfo property in Properties)
        {
            Assert.That(
                property.GetValue(settings), Is.Not.EqualTo(property.GetValue(defaults)),
                $"Give {property.Name} a custom value so that these tests cover it.");
        }
    }

    private static void AssertSameSettings(ApplicationSettings actual, ApplicationSettings expected) =>
        Assert.Multiple(() =>
        {
            foreach (PropertyInfo property in Properties)
            {
                Assert.That(property.GetValue(actual), Is.EqualTo(property.GetValue(expected)), property.Name);
            }
        });

    private static T Find<T>(Window window, string name)
        where T : Control => window.FindControl<T>(name)!;

    private static void Click(Window window, string content) => window.GetLogicalDescendants().OfType<Button>()
        .Single(button => content.Equals(button.Content))
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void SaveProfile(Window window, string name)
    {
        Find<TextBox>(window, "SessionProfileNameBox").Text = name;
        Click(window, "Save current as");
    }

    private static void SelectProfile(Window window, string name)
    {
        ListBox list = Find<ListBox>(window, "SessionProfilesList");
        list.SelectedItem = list.Items.Cast<SessionProfile>().Single(profile => profile.Name == name);
    }

    private static string? ValidationMessage(Window window) => VisibleText(window, "ValidationText");

    private static string? Notice(Window window) => VisibleText(window, "NoticeText");

    private static string? VisibleText(Window window, string name) =>
        Find<TextBlock>(window, name) is { IsVisible: true } text ? text.Text : null;

    private static void ImportSingleClient(string name)
    {
        string file = Path.Combine(ApplicationDataDirectory.Current, "single-client.json");
        Directory.CreateDirectory(ApplicationDataDirectory.Current);
        File.WriteAllText(file, $$"""
            { "clients": [{ "name": "{{name}}", "userAgent": "Test/1", "query": "port={port}",
              "key": { "kind": "Hex", "length": 8 }, "peerIdPrefix": "-TE1000-", "peerId": { "kind": "Hex", "length": 12 } }] }
            """);
        Invoke(new SettingsWindow(new ApplicationSettings()), "ImportClientProfiles", file);
    }

    private static void CompleteSettings(MainWindow window, bool saved) =>
        typeof(MainWindow).GetMethod("CompleteSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [saved]);

    private static void Invoke(Window window, string method, string path) =>
        typeof(SettingsWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [path]);
}
