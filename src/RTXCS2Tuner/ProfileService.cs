using System.IO;
using System.Text.Json;

namespace RTXCS2Tuner;

internal sealed record BackupPayload(
    DateTimeOffset CreatedUtc,
    bool ProfileExisted,
    List<SavedSettingEntry> Settings);

internal sealed record StartupState(
    DetectedGpuInfo Gpu,
    bool BackupReady,
    bool BackupCreatedThisBoot,
    string BackupFilePath,
    string StatusMessage);

internal static class ProfileService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string GetAppDataDirectory()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "RTXCS2Tuner");
    }

    public static string GetInitialBackupFilePath()
    {
        return Path.Combine(GetAppDataDirectory(), "initial_cs2_backup.json");
    }

    public static StartupState Initialize()
    {
        DetectedGpuInfo gpu = NvApiInterop.DetectInstalledGpu();
        string backupPath = GetInitialBackupFilePath();

        if (!gpu.IsNvidiaAvailable)
        {
            bool existingBackup = File.Exists(backupPath);
            return new StartupState(
                gpu,
                existingBackup,
                false,
                backupPath,
                "NVIDIA driver interface not detected.");
        }

        bool createdNow = EnsureFirstBootBackup(backupPath);
        string status = gpu.Series == RtxSeries.Unsupported
            ? "Supported GeForce RTX 20 / 30 / 40 / 50 Series GPU not detected."
            : !NvApiInterop.IsDriverVersionSupported(gpu.DriverVersion)
                ? $"NVIDIA Driver 621.40 or newer is required (detected {gpu.FormattedDriverVersion})."
                : createdNow
                    ? "Initial Counter-Strike 2 profile backup saved to AppData."
                    : "Initial Counter-Strike 2 profile backup ready in AppData.";

        return new StartupState(gpu, true, createdNow, backupPath, status);
    }

    public static bool EnsureFirstBootBackup(string? customBackupPath = null)
    {
        string backupPath = customBackupPath ?? GetInitialBackupFilePath();
        if (File.Exists(backupPath))
        {
            return false;
        }

        string dir = Path.GetDirectoryName(backupPath)!;
        Directory.CreateDirectory(dir);

        var (profileExisted, settings) = NvApiInterop.ReadCurrentCs2Snapshot();
        var payload = new BackupPayload(DateTimeOffset.UtcNow, profileExisted, settings);

        string tempPath = backupPath + ".tmp";
        string json = JsonSerializer.Serialize(payload, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, backupPath, overwrite: false);
        return true;
    }

    public static void TuneCounterStrike2(RtxSeries series)
    {
        EnsureFirstBootBackup();
        NvApiInterop.ApplySeriesProfile(series);
    }

    public static void RestoreInitialDefaults(string? customBackupPath = null)
    {
        string backupPath = customBackupPath ?? GetInitialBackupFilePath();
        if (!File.Exists(backupPath))
        {
            throw new FileNotFoundException("Initial profile backup file was not found in AppData.", backupPath);
        }

        string json = File.ReadAllText(backupPath);
        BackupPayload? payload = JsonSerializer.Deserialize<BackupPayload>(json, JsonOptions)
            ?? throw new InvalidOperationException("Initial profile backup file in AppData is invalid.");

        NvApiInterop.RestoreSnapshot(payload.ProfileExisted, payload.Settings);
    }

    public static string FormatSeriesLabel(RtxSeries series)
    {
        return series switch
        {
            RtxSeries.Series50 => "RTX 50 Series",
            RtxSeries.Series40 => "RTX 40 Series",
            RtxSeries.Series30 => "RTX 30 Series",
            RtxSeries.Series20 => "RTX 20 Series",
            _ => "Unsupported GPU"
        };
    }
}
