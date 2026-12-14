using System.IO;
using System.Text.Json;

namespace RTXCS2Tuner;

internal sealed record BackupPayload(
    DateTimeOffset CreatedUtc,
    bool ProfileExisted,
    List<SavedSettingEntry> Settings,
    uint[]? TouchedIds = null);

internal sealed record StartupState(
    DetectedGpuInfo Gpu,
    bool BackupReady,
    bool BackupCreatedThisBoot,
    string BackupFilePath,
    string StatusMessage);

internal sealed record RestoreDiffItem(
    uint Id,
    string IdHex,
    string Name,
    string CurrentDisplay,
    string TargetDisplay,
    string ActionTag);

internal sealed record RestoreOptionPlan(
    string Key,
    string Title,
    string Subtitle,
    List<SavedSettingEntry> Writes,
    List<uint> Removals,
    List<RestoreDiffItem> DiffItems)
{
    public int ChangeCount => Writes.Count + Removals.Count;
}

internal sealed record ProfileOperationReport(
    string Summary,
    int ChangedCount,
    int VerifiedCount,
    int WarningCount,
    List<string> Lines);

internal static class ProfileService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string GetAppDataDirectory()
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "RTXCS2Tuner");
    }

    public static string GetInitialBackupFilePath()
    {
        return Path.Combine(GetAppDataDirectory(), "initial_cs2_backup.json");
    }

    public static string GetBeforeTuneBackupFilePath()
    {
        return Path.Combine(GetAppDataDirectory(), "last_before_tune_backup.json");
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
            : !NvApiInterop.IsDriverVersionRecommended(gpu.DriverVersion)
                ? $"Driver {gpu.FormattedDriverVersion} detected (621.40+ recommended)."
                : createdNow
                    ? "Initial Counter-Strike 2 backup saved to AppData."
                    : "Initial Counter-Strike 2 backup ready.";

        return new StartupState(gpu, true, createdNow, backupPath, status);
    }

    public static bool EnsureFirstBootBackup(string? customBackupPath = null)
    {
        string backupPath = customBackupPath ?? GetInitialBackupFilePath();
        if (File.Exists(backupPath))
        {
            return false;
        }

        var (profileExisted, settings) = NvApiInterop.ReadCurrentCs2Snapshot();
        var payload = new BackupPayload(DateTimeOffset.UtcNow, profileExisted, settings);
        WriteJsonAtomically(backupPath, payload, overwrite: false);
        return true;
    }

    public static ProfileOperationReport TuneCounterStrike2(
        RtxSeries series,
        IReadOnlySet<uint> enabledIds,
        IReadOnlyDictionary<uint, uint> customDwords,
        IReadOnlyDictionary<uint, ulong> customQwords,
        Action<string>? log = null)
    {
        EnsureFirstBootBackup();

        var (existedBefore, beforeSettings) = NvApiInterop.ReadCurrentCs2Snapshot();
        var beforeDict = beforeSettings.ToDictionary(x => x.Id);
        var beforePayload = new BackupPayload(DateTimeOffset.UtcNow, existedBefore, beforeSettings, enabledIds.Order().ToArray());
        WriteJsonAtomically(GetBeforeTuneBackupFilePath(), beforePayload, overwrite: true);
        log?.Invoke($"Saved pre-tune snapshot ({beforeSettings.Count} existing overrides).");

        var (written, _, warnings) = NvApiInterop.ApplySeriesProfile(series, enabledIds, customDwords, customQwords, log);

        var (_, afterSettings) = NvApiInterop.ReadCurrentCs2Snapshot();
        var afterDict = afterSettings.ToDictionary(x => x.Id);

        int verified = 0;
        var lines = new List<string>();
        var refNames = ReferenceCatalog.LoadAll().ToDictionary(x => x.Id, x => x.Name);

        foreach (uint id in enabledIds.Order())
        {
            beforeDict.TryGetValue(id, out var oldVal);
            afterDict.TryGetValue(id, out var newVal);
            if (newVal is not null) verified++;
            if (oldVal != newVal)
            {
                string name = refNames.GetValueOrDefault(id, $"0x{id:X8}");
                lines.Add($"{name} (0x{id:X8}): {FormatEntry(oldVal)} -> {FormatEntry(newVal)}");
            }
        }

        string summary = warnings.Count == 0
            ? $"Tuned {verified} settings · Verified"
            : $"Tuned {verified} settings · {warnings.Count} skipped";
        return new ProfileOperationReport(summary, lines.Count, verified, warnings.Count, lines);
    }

    public static List<RestoreOptionPlan> BuildRestorePlans()
    {
        var plans = new List<RestoreOptionPlan>();
        var (_, liveSettings) = NvApiInterop.ReadCurrentCs2Snapshot();
        var liveDict = liveSettings.ToDictionary(x => x.Id);
        var refNames = ReferenceCatalog.LoadAll().ToDictionary(x => x.Id, x => x.Name);

        BackupPayload? initial = ReadBackup(GetInitialBackupFilePath());
        if (initial is not null)
        {
            plans.Add(CreateManagedRestorePlan(
                "initial",
                "Original First-Boot Backup",
                $"Captured {initial.CreatedUtc.LocalDateTime:yyyy-MM-dd HH:mm}  ·  Reverts managed tuner settings only",
                initial,
                ProfileCatalog.AllManagedIds,
                liveDict,
                refNames));
        }

        BackupPayload? beforeTune = ReadBackup(GetBeforeTuneBackupFilePath());
        if (beforeTune is not null && beforeTune.TouchedIds is { Length: > 0 })
        {
            plans.Add(CreateManagedRestorePlan(
                "undo",
                "Before Last Tune",
                $"Captured {beforeTune.CreatedUtc.LocalDateTime:yyyy-MM-dd HH:mm}  ·  Undoes only the last tune ({beforeTune.TouchedIds.Length} settings)",
                beforeTune,
                beforeTune.TouchedIds.ToHashSet(),
                liveDict,
                refNames));
        }

        return plans;
    }

    private static RestoreOptionPlan CreateManagedRestorePlan(
        string key,
        string title,
        string subtitle,
        BackupPayload backup,
        IReadOnlySet<uint> scopeIds,
        Dictionary<uint, SavedSettingEntry> liveDict,
        Dictionary<uint, string> refNames)
    {
        var savedDict = backup.Settings.ToDictionary(x => x.Id);
        var writes = new List<SavedSettingEntry>();
        var removals = new List<uint>();
        var diffs = new List<RestoreDiffItem>();

        foreach (uint id in scopeIds.Order())
        {
            liveDict.TryGetValue(id, out var liveVal);
            savedDict.TryGetValue(id, out var savedVal);
            if (liveVal == savedVal) continue;

            string name = refNames.GetValueOrDefault(id, $"0x{id:X8}");
            if (savedVal is null)
            {
                removals.Add(id);
                diffs.Add(new RestoreDiffItem(id, $"0x{id:X8}", name, FormatEntry(liveVal), "Driver Default", "REMOVE"));
            }
            else
            {
                writes.Add(savedVal);
                diffs.Add(new RestoreDiffItem(id, $"0x{id:X8}", name, FormatEntry(liveVal), FormatEntry(savedVal), "RESTORE"));
            }
        }

        return new RestoreOptionPlan(key, title, subtitle, writes, removals, diffs);
    }

    public static ProfileOperationReport ExecuteRestorePlan(RestoreOptionPlan plan, Action<string>? log = null)
    {
        if (plan.ChangeCount == 0)
        {
            return new ProfileOperationReport("Profile already matches backup.", 0, 0, 0, []);
        }

        var (restored, removed, warnings) = NvApiInterop.RestoreManagedDelta(plan.Writes, plan.Removals, log);
        var (_, afterSettings) = NvApiInterop.ReadCurrentCs2Snapshot();
        var afterDict = afterSettings.ToDictionary(x => x.Id);

        int verified = 0;
        var lines = new List<string>();
        foreach (var item in plan.DiffItems)
        {
            afterDict.TryGetValue(item.Id, out var nowVal);
            bool ok = item.ActionTag == "REMOVE" ? nowVal is null : nowVal is not null;
            if (ok) verified++;
            lines.Add($"{item.Name} ({item.IdHex}): {item.CurrentDisplay} -> {item.TargetDisplay}");
        }

        string summary = warnings.Count == 0
            ? $"Restored {restored + removed} settings · Verified"
            : $"Restored {restored + removed} settings · {warnings.Count} warnings";
        return new ProfileOperationReport(summary, restored + removed, verified, warnings.Count, lines);
    }

    public static List<string> CompareLiveAgainstInitialBackup()
    {
        BackupPayload? initial = ReadBackup(GetInitialBackupFilePath());
        if (initial is null)
        {
            return ["Original backup not found."];
        }

        var (_, liveSettings) = NvApiInterop.ReadCurrentCs2Snapshot();
        var savedDict = initial.Settings.ToDictionary(x => x.Id);
        var liveDict = liveSettings.ToDictionary(x => x.Id);
        var refNames = ReferenceCatalog.LoadAll().ToDictionary(x => x.Id, x => x.Name);

        var lines = new List<string>();
        foreach (uint id in ProfileCatalog.AllManagedIds.Union(liveDict.Keys).Union(savedDict.Keys).Order())
        {
            savedDict.TryGetValue(id, out var origVal);
            liveDict.TryGetValue(id, out var curVal);
            if (origVal == curVal) continue;

            string name = refNames.GetValueOrDefault(id, $"0x{id:X8}");
            string scope = ProfileCatalog.AllManagedIds.Contains(id) ? "" : " [External]";
            lines.Add($"{name} (0x{id:X8}){scope}: {FormatEntry(origVal)} -> {FormatEntry(curVal)}");
        }

        if (lines.Count == 0)
        {
            lines.Add("Live Counter-Strike 2 profile matches initial backup (0 differences).");
        }

        return lines;
    }

    private static BackupPayload? ReadBackup(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<BackupPayload>(File.ReadAllText(path), JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static void WriteJsonAtomically(string path, BackupPayload payload, bool overwrite)
    {
        string dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        string tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(payload, JsonOptions));
            File.Move(tempPath, path, overwrite: overwrite);
        }
        catch (IOException) when (!overwrite && File.Exists(path))
        {
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    public static string FormatEntry(SavedSettingEntry? entry)
    {
        if (entry is null) return "Driver Default";
        if (entry.Dword.HasValue) return $"0x{entry.Dword.Value:X8}";
        if (entry.Qword.HasValue) return $"0x{entry.Qword.Value:X16}";
        if (entry.Text is not null) return entry.Text;
        return $"Type {entry.Type}";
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
