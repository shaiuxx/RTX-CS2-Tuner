using System.IO;
using System.Text.Json;

namespace RTXCS2Tuner;

internal sealed record BackupPayload(
    DateTimeOffset CreatedUtc,
    bool ProfileExisted,
    List<SavedSettingEntry> Settings,
    uint[]? TouchedIds = null);

public sealed record LiveProfileItem(
    uint Id,
    string IdHex,
    string Name,
    string Group,
    string CurrentValueHex,
    string DefaultValueHex,
    string StatusTag,
    bool IsDiff,
    bool IsValueDiff,
    bool IsManaged,
    bool IsExternal);

internal sealed record LiveProfileSnapshot(
    bool HasActiveProfile,
    bool MatchesDefaults,
    bool DiffersFromDefaults,
    int ActiveManagedCount,
    int TotalPresetCount,
    int ValueDiffCount,
    int UnsetCount,
    int ExternalCount,
    Dictionary<uint, ulong> LiveNumericValues,
    List<LiveProfileItem> Items);

internal sealed record StartupState(
    DetectedGpuInfo Gpu,
    bool BackupReady,
    bool BackupCreatedThisBoot,
    string BackupFilePath,
    string StatusMessage,
    LiveProfileSnapshot LiveProfile);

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
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RTXCS2Tuner");
    }

    public static string GetInitialBackupFilePath()
    {
        return Path.Combine(GetAppDataDirectory(), "initial_cs2_backup.json");
    }

    public static string GetBeforeTuneBackupFilePath()
    {
        return Path.Combine(GetAppDataDirectory(), "last_before_tune_backup.json");
    }

    public static bool HasAnyBackup()
    {
        return File.Exists(GetInitialBackupFilePath()) || File.Exists(GetBeforeTuneBackupFilePath());
    }

    public static StartupState Initialize()
    {
        DetectedGpuInfo gpu = NvApiInterop.DetectInstalledGpu();
        string backupPath = GetInitialBackupFilePath();

        if (!gpu.IsNvidiaAvailable)
        {
            bool existingBackup = File.Exists(backupPath);
            var emptyLive = new LiveProfileSnapshot(false, false, false, 0, 0, 0, 0, 0, [], []);
            return new StartupState(
                gpu,
                existingBackup,
                false,
                backupPath,
                "NVIDIA driver interface not detected.",
                emptyLive);
        }

        bool createdNow = false;
        bool backupReady = File.Exists(backupPath);
        string? drsWarning = null;
        try
        {
            createdNow = EnsureFirstBootBackup(backupPath);
            backupReady = true;
        }
        catch (Exception ex)
        {
            drsWarning = ex.Message;
        }

        LiveProfileSnapshot liveProfile;
        try
        {
            liveProfile = ReadLiveProfileSnapshot(gpu.Series, gpu.MemoryBusBits);
        }
        catch
        {
            liveProfile = new LiveProfileSnapshot(false, false, false, 0, 0, 0, 0, 0, [], []);
        }

        string status = gpu.Series == RtxSeries.Unsupported
            ? "Supported GeForce RTX 20 / 30 / 40 / 50 Series GPU not detected."
            : drsWarning is not null
                ? $"Profile read warning: {drsWarning}"
                : !NvApiInterop.IsDriverVersionRecommended(gpu.DriverVersion)
                    ? $"Driver {gpu.FormattedDriverVersion} detected (621.40+ recommended)."
                    : createdNow
                        ? "Initial Counter-Strike 2 backup saved to AppData."
                        : "Initial Counter-Strike 2 backup ready.";

        return new StartupState(gpu, backupReady, createdNow, backupPath, status, liveProfile);
    }

    public static LiveProfileSnapshot ReadLiveProfileSnapshot(RtxSeries series, uint memoryBusBits)
    {
        var (_, liveSettings) = NvApiInterop.ReadCurrentCs2Snapshot();
        return BuildLiveProfileSnapshot(series, memoryBusBits, liveSettings);
    }

    public static LiveProfileSnapshot BuildLiveProfileSnapshot(RtxSeries series, uint memoryBusBits, IReadOnlyList<SavedSettingEntry> liveSettings)
    {
        RtxSeries effectiveSeries = series == RtxSeries.Unsupported ? RtxSeries.Series50 : series;
        var (dwords, qwords, _) = ProfileCatalog.BuildForSeries(effectiveSeries, memoryBusBits);
        var refMap = ReferenceCatalog.LoadAll().ToDictionary(x => x.Id);

        var liveDict = new Dictionary<uint, SavedSettingEntry>();
        var liveNumeric = new Dictionary<uint, ulong>();
        foreach (var entry in liveSettings)
        {
            liveDict[entry.Id] = entry;
            if (entry.Dword.HasValue) liveNumeric[entry.Id] = entry.Dword.Value;
            else if (entry.Qword.HasValue) liveNumeric[entry.Id] = entry.Qword.Value;
        }

        var presetEntries = new List<(uint Id, ulong Value, bool IsQword)>(dwords.Count + qwords.Count);
        foreach (var d in dwords) presetEntries.Add((d.Id, d.Value, false));
        foreach (var q in qwords) presetEntries.Add((q.Id, q.Value, true));
        var presetIdSet = presetEntries.Select(x => x.Id).ToHashSet();

        int activeManaged = 0;
        int valueDiffs = 0;
        int unsetCount = 0;
        int externalCount = 0;
        var items = new List<LiveProfileItem>(presetEntries.Count + liveSettings.Count);

        foreach (var (id, defVal, isQword) in presetEntries)
        {
            string idHex = $"0x{id:X8}";
            string name = refMap.TryGetValue(id, out var re) ? re.Name : idHex;
            string group = re?.Group ?? "Other";
            string defHex = isQword ? $"0x{defVal:X16}" : $"0x{(uint)defVal:X8}";

            if (liveDict.TryGetValue(id, out var liveEntry))
            {
                activeManaged++;
                string curHex = FormatEntry(liveEntry);
                bool matches = isQword
                    ? liveEntry.Qword.HasValue && liveEntry.Qword.Value == defVal
                    : liveEntry.Dword.HasValue && liveEntry.Dword.Value == (uint)defVal;

                if (matches)
                {
                    items.Add(new LiveProfileItem(id, idHex, name, group, curHex, defHex, "MATCHES", false, false, true, false));
                }
                else
                {
                    valueDiffs++;
                    items.Add(new LiveProfileItem(id, idHex, name, group, curHex, defHex, "DIFFERS", true, true, true, false));
                }
            }
            else
            {
                unsetCount++;
                items.Add(new LiveProfileItem(id, idHex, name, group, "Not set", defHex, "UNSET", true, false, true, false));
            }
        }

        foreach (var entry in liveSettings)
        {
            if (presetIdSet.Contains(entry.Id)) continue;
            externalCount++;
            string idHex = $"0x{entry.Id:X8}";
            string name = refMap.TryGetValue(entry.Id, out var re) ? re.Name : $"Custom Setting ({idHex})";
            string group = re?.Group ?? "External Profile Setting";
            items.Add(new LiveProfileItem(entry.Id, idHex, name, group, FormatEntry(entry), "Not managed", "EXTERNAL", true, false, false, true));
        }

        bool hasActive = activeManaged > 0 || externalCount > 0;
        bool matchesDefaults = hasActive && valueDiffs == 0 && unsetCount == 0 && externalCount == 0;
        bool differsFromDefaults = hasActive && !matchesDefaults;

        var ordered = items
            .OrderBy(x => x.StatusTag switch
            {
                "DIFFERS" => 0,
                "EXTERNAL" => 1,
                "UNSET" => 2,
                _ => 3
            })
            .ThenBy(x => x.Name)
            .ToList();

        return new LiveProfileSnapshot(
            hasActive,
            matchesDefaults,
            differsFromDefaults,
            activeManaged,
            presetEntries.Count,
            valueDiffs,
            unsetCount,
            externalCount,
            liveNumeric,
            ordered);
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
        var beforeDict = ToSettingMap(beforeSettings);

        var (seriesDwords, seriesQwords, _) = ProfileCatalog.BuildForSeries(series);
        var activeSeriesIds = new HashSet<uint>(seriesDwords.Select(x => x.Id).Concat(seriesQwords.Select(x => x.Id)));
        var disabledSeriesIds = activeSeriesIds.Where(id => !enabledIds.Contains(id)).Order().ToList();

        BackupPayload? initial = ReadBackup(GetInitialBackupFilePath());
        var initialDict = initial is not null ? ToSettingMap(initial.Settings) : [];
        var uncheckedRestores = new List<SavedSettingEntry>();
        var uncheckedRemovals = new List<uint>();

        foreach (uint disabledId in disabledSeriesIds)
        {
            beforeDict.TryGetValue(disabledId, out var curVal);
            initialDict.TryGetValue(disabledId, out var origVal);
            if (curVal == origVal) continue;
            if (origVal is not null)
            {
                uncheckedRestores.Add(origVal);
            }
            else if (curVal is not null)
            {
                uncheckedRemovals.Add(disabledId);
            }
        }

        var beforePayload = new BackupPayload(DateTimeOffset.UtcNow, existedBefore, beforeSettings, activeSeriesIds.Order().ToArray());
        WriteJsonAtomically(GetBeforeTuneBackupFilePath(), beforePayload, overwrite: true);
        log?.Invoke($"Saved pre-tune snapshot ({beforeSettings.Count} existing overrides).");

        var (_, _, warnings) = NvApiInterop.ApplySeriesProfile(
            series,
            enabledIds,
            customDwords,
            customQwords,
            uncheckedRestores,
            uncheckedRemovals,
            log);

        var (_, afterSettings) = NvApiInterop.ReadCurrentCs2Snapshot();
        var afterDict = ToSettingMap(afterSettings);

        int verified = 0;
        var lines = new List<string>();
        var refNames = ReferenceCatalog.LoadAll().ToDictionary(x => x.Id, x => x.Name);

        foreach (uint id in activeSeriesIds.Order())
        {
            beforeDict.TryGetValue(id, out var oldVal);
            afterDict.TryGetValue(id, out var newVal);
            if (enabledIds.Contains(id) && newVal is not null) verified++;
            if (oldVal != newVal)
            {
                string name = refNames.GetValueOrDefault(id, $"0x{id:X8}");
                lines.Add($"{name} (0x{id:X8}): {FormatEntry(oldVal)} -> {FormatEntry(newVal)}");
            }
        }

        string revertedNote = uncheckedRestores.Count + uncheckedRemovals.Count > 0
            ? $" · {uncheckedRestores.Count + uncheckedRemovals.Count} unchecked reverted"
            : "";
        string summary = warnings.Count == 0
            ? $"Tuned {verified} settings{revertedNote} · Verified"
            : $"Tuned {verified} settings{revertedNote} · {warnings.Count} skipped";
        return new ProfileOperationReport(summary, lines.Count, verified, warnings.Count, lines);
    }

    public static List<RestoreOptionPlan> BuildRestorePlans()
    {
        var plans = new List<RestoreOptionPlan>();
        var (_, liveSettings) = NvApiInterop.ReadCurrentCs2Snapshot();
        var liveDict = ToSettingMap(liveSettings);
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
        var savedDict = ToSettingMap(backup.Settings);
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
        var afterDict = ToSettingMap(afterSettings);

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
        var savedDict = ToSettingMap(initial.Settings);
        var liveDict = ToSettingMap(liveSettings);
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

    private static Dictionary<uint, SavedSettingEntry> ToSettingMap(IEnumerable<SavedSettingEntry> entries)
    {
        var map = new Dictionary<uint, SavedSettingEntry>();
        foreach (var entry in entries)
        {
            map[entry.Id] = entry;
        }
        return map;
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
