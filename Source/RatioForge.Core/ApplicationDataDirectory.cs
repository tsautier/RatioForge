namespace RatioForge;

/// <summary>Directory that holds the settings, profiles, client catalog, and debug log.</summary>
internal static class ApplicationDataDirectory
{
    /// <summary>Gets or sets the directory; tests redirect it so that they never touch the user's files.</summary>
    internal static string Current { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "RatioForge");
}
