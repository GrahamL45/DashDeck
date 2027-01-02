using System.Text.Json;
using System.Text.Json.Serialization;

namespace DashDeck.Models;

internal sealed class AppSettings
{
    public string GameDirectory { get; set; } = "";
    public string ModsDirectory { get; set; } = "";
    public string TexturePacksDirectory { get; set; } = "";
    public string TexturePackDirectDownloadUrl { get; set; } = "";
    public List<TexturePackInstallRecord> TexturePackInstallRecords { get; set; } = [];
    public string ScreenshotDirectory { get; set; } = "";
    public string ScreenshotFormat { get; set; } = "PNG";
    public string GeodeInstallerDirectory { get; set; } = "";
    public string RecordingDirectory { get; set; } = "";
    public string RecordingQuality { get; set; } = "Balanced";
    public int RecordingFrameRate { get; set; } = 60;
    public string MicrophoneDeviceId { get; set; } = "";
    public double OverlayOpacity { get; set; } = 1.0;
    public bool OverlayShowFps { get; set; } = true;
    public bool OverlayShowCpuGpu { get; set; } = true;
    public bool OverlayShowSessionInfo { get; set; } = true;
    public bool OverlayShowVolume { get; set; }
    public bool OverlayCompact { get; set; }
    public string OverlayHotkey { get; set; } = "F10";
    public string OverlayCorner { get; set; } = "TopLeft";
    public double OverlayScale { get; set; } = 1.0;
    public string Theme { get; set; } = "Midnight";
    public string AccentColor { get; set; } = "Mint";
    public bool LaunchAtStartup { get; set; }
    public bool HasCompletedSetup { get; set; }
    public int FocusDurationMinutes { get; set; } = 25;
    public int BreakDurationMinutes { get; set; } = 5;
    public int FocusCyclesCompleted { get; set; }
}

internal static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DashDeck", "settings.json");

    public static AppSettings Load()
    {
        if (!File.Exists(SettingsPath))
        {
            var firstLaunchSettings = new AppSettings
            {
                ScreenshotDirectory = GetDefaultScreenshotDirectory()
            };
            Save(firstLaunchSettings);
            return firstLaunchSettings;
        }

        var json = File.ReadAllText(SettingsPath);
        var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)
            ?? throw new InvalidDataException($"Settings file is empty: {SettingsPath}");
        using var document = JsonDocument.Parse(json);
        var hasSetupFlag = document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty(nameof(AppSettings.HasCompletedSetup), out _);
        var changed = false;
        if (!hasSetupFlag)
        {
            settings.HasCompletedSetup = true;
            changed = true;
        }
        if (string.IsNullOrWhiteSpace(settings.ScreenshotDirectory))
        {
            settings.ScreenshotDirectory = GetDefaultScreenshotDirectory();
            changed = true;
        }
        if (string.IsNullOrWhiteSpace(settings.GeodeInstallerDirectory))
        {
            settings.GeodeInstallerDirectory = GetDefaultGeodeInstallerDirectory();
            changed = true;
        }
        if (string.IsNullOrWhiteSpace(settings.RecordingDirectory))
        {
            settings.RecordingDirectory = GetDefaultRecordingDirectory();
            changed = true;
        }
        if (settings.RecordingQuality is not ("High" or "Balanced" or "Small"))
        {
            settings.RecordingQuality = "Balanced";
            changed = true;
        }
        if (settings.RecordingFrameRate is not (30 or 60))
        {
            settings.RecordingFrameRate = 60;
            changed = true;
        }
        var focusDuration = Math.Clamp(settings.FocusDurationMinutes, 5, 180);
        if (focusDuration != settings.FocusDurationMinutes)
        {
            settings.FocusDurationMinutes = focusDuration;
            changed = true;
        }
        var breakDuration = Math.Clamp(settings.BreakDurationMinutes, 1, 60);
        if (breakDuration != settings.BreakDurationMinutes)
        {
            settings.BreakDurationMinutes = breakDuration;
            changed = true;
        }
        if (settings.FocusCyclesCompleted < 0)
        {
            settings.FocusCyclesCompleted = 0;
            changed = true;
        }
        settings.TexturePackInstallRecords ??= [];
        settings.MicrophoneDeviceId ??= "";
        if (settings.ScreenshotFormat is not ("PNG" or "JPEG" or "SVG"))
        {
            settings.ScreenshotFormat = "PNG";
            changed = true;
        }
        if (settings.Theme is not ("Midnight" or "Ocean" or "Graphite"))
        {
            settings.Theme = "Midnight";
            changed = true;
        }
        if (settings.AccentColor is not ("Mint" or "Cyan" or "Violet" or "Amber" or "Rose"))
        {
            settings.AccentColor = "Mint";
            changed = true;
        }
        if (settings.OverlayHotkey is not ("F8" or "F9" or "F10" or "F11" or "F12"))
        {
            settings.OverlayHotkey = "F10";
            changed = true;
        }
        if (settings.OverlayCorner is not ("TopLeft" or "TopRight" or "BottomLeft" or "BottomRight"))
        {
            settings.OverlayCorner = "TopLeft";
            changed = true;
        }
        if (double.IsNaN(settings.OverlayScale) || double.IsInfinity(settings.OverlayScale))
        {
            settings.OverlayScale = 1.0;
            changed = true;
        }
        var overlayScale = Math.Clamp(settings.OverlayScale, 0.75, 1.5);
        if (overlayScale != settings.OverlayScale)
        {
            settings.OverlayScale = overlayScale;
            changed = true;
        }
        if (double.IsNaN(settings.OverlayOpacity) || double.IsInfinity(settings.OverlayOpacity))
        {
            settings.OverlayOpacity = 1.0;
            changed = true;
        }
        settings.OverlayOpacity = Math.Clamp(settings.OverlayOpacity, 0.3, 1.0);
        if (changed)
            Save(settings);
        return settings;
    }

    public static string GetDefaultScreenshotDirectory()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var oneDriveRoots = new[]
            {
                Environment.GetEnvironmentVariable("OneDrive"),
                Environment.GetEnvironmentVariable("OneDriveCommercial"),
                Environment.GetEnvironmentVariable("OneDriveConsumer")
            }
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Concat(Directory.Exists(profile)
                ? Directory.EnumerateDirectories(profile, "OneDrive*", SearchOption.TopDirectoryOnly)
                : [])
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var root in oneDriveRoots)
        {
            if (Directory.Exists(root))
                return Path.Combine(root!, "Pictures", "DashDeck");
        }

        return Path.Combine(profile, "Pictures", "DashDeck");
    }

    public static string GetDefaultGeodeInstallerDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "DashDeck");

    public static string GetDefaultRecordingDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "DashDeck");

    public static void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        var temporaryPath = $"{SettingsPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings, JsonOptions));
            File.Move(temporaryPath, SettingsPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }
}
