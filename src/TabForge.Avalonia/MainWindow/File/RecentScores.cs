using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TabForge.Avalonia;

/// <summary>Shares the score history across windows through the current app settings.</summary>
internal sealed class RecentScores(MainWindowSettings? settings = null)
{
    private const int Limit = 10;
    private static readonly StringComparer Comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private string[] _local = [];

    internal IReadOnlyList<string> Paths => (settings?.Settings.RecentScores ?? _local)
        .Where(path => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
        .Distinct(Comparer).Take(Limit).ToArray();

    internal void Remember(string path)
    {
        var full = Path.GetFullPath(path);
        var paths = Paths;
        if (paths.FirstOrDefault() == full) return;
        Store(paths.Prepend(full).Distinct(Comparer).Take(Limit).ToArray());
    }

    internal void Clear() => Store([]);

    private void Store(string[] paths)
    {
        if (settings is null) _local = paths;
        else
        {
            settings.Settings.RecentScores = paths;
            settings.SaveSettingsQuietly();
        }
    }
}
