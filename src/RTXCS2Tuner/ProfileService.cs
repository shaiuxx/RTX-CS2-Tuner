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

    public static ProfileResult TuneCounterStrike2(RtxSeries series, IProgress<string> log)
    {
        if (series == RtxSeries.Unsupported)
        {
            throw new InvalidOperationException("Unsupported GPU series.");
        }

        log.Report("Checking the initial backup...");
        EnsureFirstBootBackup();
        var (dwords, qwords, excludedIds) = ProfileCatalog.BuildForSeries(series);
        var settings = dwords.Select(x => new SavedSettingEntry(x.Id, (int)DrsValueType.Dword, Dword: x.Value))
            .Concat(qwords.Select(x => new SavedSettingEntry(x.Id, (int)DrsValueType.Qword, Qword: x.Value)))
            .ToList();

        return RunWithLog(log, settings, excludedIds,
            () => NvApiInterop.ApplySeriesProfile(settings, excludedIds, log));
    }

    private static BackupPayload ReadBackup(string? customBackupPath = null)
    {
        string backupPath = customBackupPath ?? GetInitialBackupFilePath();
        if (!File.Exists(backupPath))
        {
            throw new FileNotFoundException("Initial profile backup file was not found in AppData.", backupPath);
        }

        string json = File.ReadAllText(backupPath);
        return JsonSerializer.Deserialize<BackupPayload>(json, JsonOptions)
            ?? throw new InvalidOperationException("Initial profile backup file in AppData is invalid.");
    }

    public static ProfileResult CompareBackup(IProgress<string> log)
    {
        var backup = ReadBackup();
        log.Report($"Initial backup · {backup.CreatedUtc.LocalDateTime:g} · Overrides: {backup.Settings.Count}");
        var (found, settings) = NvApiInterop.ReadCurrentCs2Snapshot();
        if (!found) throw new InvalidOperationException("Current CS2 profile was not found.");
        log.Report($"Current CS2 profile · Overrides: {settings.Count}");
        return ProfileLog.Compare(backup.Settings.ToDictionary(x => x.Id), settings.ToDictionary(x => x.Id), log);
    }

    public static ProfileResult RestoreInitialDefaults(IProgress<string> log, string? customBackupPath = null)
    {
        log.Report("Reading the initial backup...");
        var payload = ReadBackup(customBackupPath);
        return RunWithLog(log, payload.Settings, null,
            () => NvApiInterop.RestoreSnapshot(payload.ProfileExisted, payload.Settings, log));
    }

    private static ProfileResult RunWithLog(IProgress<string> log, IReadOnlyList<SavedSettingEntry> settings,
        IReadOnlyList<uint>? excludedIds, Action apply)
    {
        log.Report("Reading current CS2 overrides...");
        var before = NvApiInterop.ReadCurrentCs2Snapshot().Settings.ToDictionary(x => x.Id);

        // Restore replaces all overrides. Tuning preserves unrelated settings.
        var expected = new Dictionary<uint, SavedSettingEntry>();
        if (excludedIds is not null)
        {
            expected = new(before);
            foreach (uint id in excludedIds) expected.Remove(id);
        }
        foreach (var entry in settings) expected[entry.Id] = entry;

        apply();

        log.Report("Reloading the profile to verify changes...");
        try
        {
            var (found, after) = NvApiInterop.ReadCurrentCs2Snapshot();
            if (!found && (before.Count > 0 || expected.Count > 0))
            {
                throw new InvalidOperationException("CS2 profile was not found after saving.");
            }
            return ProfileLog.Compare(before, after.ToDictionary(x => x.Id), log, expected);
        }
        catch (Exception ex)
        {
            log.Report($"Verification failed: {ex.Message}");
            return new ProfileResult("Could not verify the saved profile. Check the activity log.", false);
        }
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
