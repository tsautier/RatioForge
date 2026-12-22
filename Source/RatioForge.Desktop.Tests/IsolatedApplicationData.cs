namespace RatioForge.Desktop.Tests;

using System;
using System.IO;
using System.Runtime.CompilerServices;

/// <summary>Redirects application data to a temporary directory before any test or catalog code runs.</summary>
internal static class IsolatedApplicationData
{
    [ModuleInitializer]
    internal static void Redirect()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"ratioforge-test-data-{Guid.NewGuid():N}");
        ApplicationDataDirectory.Current = directory;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        };
    }
}
