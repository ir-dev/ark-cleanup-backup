using System.Text.Json;
using ArkCleanup.Json;
using ArkCleanup.Scanning;

namespace ArkCleanup.Settings;

public enum ThemeChoice { System, Light, Dark }

/// <summary>The person's own choices, kept in %LOCALAPPDATA%\ARK Cleanup\settings.json. Policy always wins over these.</summary>
public sealed record UserSettings
{
    public int TempMinAgeDays { get; init; } = 2;
    public int LargeFileMB { get; init; } = 500;
    public int StaleDays { get; init; } = 180;
    public int ScreenshotDays { get; init; } = 90;
    public int DuplicateMinMB { get; init; } = 5;
    public bool FindDuplicates { get; init; } = true;
    public bool RecycleByDefault { get; init; } = true;
    public ThemeChoice Theme { get; init; } = ThemeChoice.System;
    public List<string> ExcludedFolders { get; init; } = [];
    public List<string> ExtraFolders { get; init; } = [];
    public List<string> HiddenIds { get; init; } = [];

    public ScanOptions ToOptions() => new()
    {
        TempMinAgeDays = Math.Clamp(TempMinAgeDays, 0, 365),
        LargeFileBytes = (long)Math.Clamp(LargeFileMB, 50, 1_000_000) << 20,
        StaleDays = Math.Clamp(StaleDays, 7, 3650),
        ScreenshotDays = Math.Clamp(ScreenshotDays, 7, 3650),
        DuplicateMinBytes = (long)Math.Clamp(DuplicateMinMB, 1, 100_000) << 20,
        IncludeDuplicates = FindDuplicates,
        Excluded = ExcludedFolders.Select(Environment.ExpandEnvironmentVariables).ToArray(),
        ExtraRoots = ExtraFolders.Select(Environment.ExpandEnvironmentVariables).Where(Directory.Exists).ToArray(),
        Hidden = HiddenIds.ToHashSet(StringComparer.Ordinal),
    };
}

/// <summary>Loads and saves settings; a missing or broken file means defaults, never a crash.</summary>
public sealed class SettingsStore(string? file)
{
    public string? File => file;

    public UserSettings Load()
    {
        if (file is null) return new UserSettings();
        try
        {
            if (!System.IO.File.Exists(file)) return new UserSettings();
            return JsonSerializer.Deserialize(System.IO.File.ReadAllText(file), ArkCleanupJson.Default.UserSettings) ?? new UserSettings();
        }
        catch (Exception) { return new UserSettings(); }
    }

    public void Save(UserSettings settings)
    {
        if (file is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string tmp = file + ".tmp";
        System.IO.File.WriteAllText(tmp, JsonSerializer.Serialize(settings, ArkCleanupJson.Default.UserSettings));
        System.IO.File.Move(tmp, file, overwrite: true);
    }
}
