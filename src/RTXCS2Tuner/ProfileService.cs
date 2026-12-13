using System.IO;

namespace RTXCS2Tuner;

internal sealed record StartupState(DetectedGpuInfo Gpu, InitialBackup? Backup, string StatusMessage);

internal sealed record ProfileOverview(
    IReadOnlyDictionary<uint, SavedSettingEntry> Current, int FromOriginal, int? FromApplied,
    int? AppliedChanges, BackupPayload? Applied, string? Warning)
{
    public IReadOnlyDictionary<uint, DriverValue> DriverValues { get; init; } = new Dictionary<uint, DriverValue>();
    private string DifferenceLabel => FromApplied == 1 ? "1 difference" : $"{FromApplied} differences";

    public string Status => Warning ?? (FromApplied switch
    {
        0 => "Applied · Matches the last verified profile",
        null => FromOriginal == 0 ? "Original profile · No applied backup yet" : "No applied backup yet",
        _ when FromOriginal == 0 => $"Original profile · {DifferenceLabel} from last applied",
        _ => $"Modified · {DifferenceLabel} from last applied"
    });

    public static ProfileOverview Compare(BackupPayload original, BackupPayload? applied,
        BackupPayload current, string? warning = null)
    {
        return new(current.Settings.ToDictionary(x => x.Id), Differences(original, current),
            applied is null ? null : Differences(applied, current),
            applied is null ? null : Differences(original, applied), applied, warning)
        {
            DriverValues = current.DriverValues?.ToDictionary(x => x.Id) ?? new()
        };
    }

    private static int Differences(BackupPayload a, BackupPayload b)
    {
        if (a.DriverValues is not null && b.DriverValues is not null)
        {
            var values = b.DriverValues.ToDictionary(x => x.Id);
            return a.DriverValues.Count(x => !values.TryGetValue(x.Id, out var current) ||
                current.Value != x.Value || current.Source != x.Source) +
                values.Keys.Except(a.DriverValues.Select(x => x.Id)).Count();
        }
        var left = a.Settings.ToDictionary(x => x.Id);
        var right = b.Settings.ToDictionary(x => x.Id);
        return left.Keys.Union(right.Keys).Count(id => left.GetValueOrDefault(id) != right.GetValueOrDefault(id));
    }
}

internal static class ProfileService
{
    private static readonly string BackupFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RTXCS2Tuner");
    private static readonly BackupStore Backups = new(
        Path.Combine(BackupFolder, "initial_cs2_backup.json"),
        Path.Combine(BackupFolder, "applied_cs2_backup.json"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RTXCS2Tuner", "initial_cs2_backup.original.json"));

    public static StartupState Initialize()
    {
        DetectedGpuInfo gpu = NvApiInterop.DetectInstalledGpu();
        if (!gpu.IsNvidiaAvailable)
        {
            return new(gpu, null, "NVIDIA driver interface not detected.");
        }

        try
        {
            var backup = Backups.Initialize(NvApiInterop.ReadProfile, upgradeLegacy: true);
            string status = gpu.Series == RtxSeries.Unsupported
                ? "Supported GeForce RTX 20 / 30 / 40 / 50 Series GPU not detected."
                : backup.Status;
            return new(gpu, backup, status);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new(gpu, null, ex.Message);
        }
    }

    public static ProfileOverview ReadOverview()
    {
        var original = Backups.Read().Payload;
        var current = NvApiInterop.ReadProfile();
        BackupPayload? applied = null;
        string? warning = null;
        try
        {
            applied = Backups.ReadApplied();
            if (applied?.Pending == true)
            {
                warning = "Last tune unverified. The pre-tune backup is available in Restore My Defaults.";
                applied = null;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            warning = $"Cannot compare last applied profile. {ex.Message}";
        }
        return ProfileOverview.Compare(original, applied, current, warning);
    }

    public static ProfileResult TuneCounterStrike2(RtxSeries series, TuneOptions options, IProgress<string> log)
    {
        log.Report(Backups.Read().Description);
        if (options.KeepReflex) log.Report("Keeping current low latency and pre-render settings.");
        if (options.KeepGsync) log.Report("Keeping current G-SYNC and VRR settings.");
        if (options.SkippedIds is { Length: > 0 } skipped)
            log.Report($"Advanced · {skipped.Length} settings unchecked.");
        var profile = NvApiInterop.ReadProfile();
        var before = profile.Settings.ToDictionary(x => x.Id);
        var plan = TuningPlan.Create(series, options, before);
        var expected = new Dictionary<uint, SavedSettingEntry>(before);
        foreach (uint id in plan.Removals) expected.Remove(id);
        foreach (var entry in plan.Writes) expected[entry.Id] = entry;
        log.Report($"Tune CS2 · {plan.Writes.Count} to set · {plan.Removals.Count} to remove");
        if (plan.Count == 0)
            return new("No changes needed. The previous backups were kept.", true);
        var pending = Backups.PrepareTune(profile, plan);
        log.Report($"Saved {pending.BeforeTune!.Count} entries before changing the driver.");
        NvApiInterop.ApplySeriesProfile(plan.Writes, plan.Removals, log);
        return Verify(pending, expected, log, options);
    }

    public static ProfileResult CompareBackup(IProgress<string> log)
    {
        var original = Backups.Read();
        log.Report(original.Description);
        var overview = ReadOverview();
        log.Report($"Current CS2 profile · Overrides: {overview.Current.Count}");
        void ReportChanges(BackupPayload saved, string label)
        {
            if (saved.DriverValues is null)
            {
                ProfileLog.Compare(saved.Settings.ToDictionary(x => x.Id), overview.Current, log, comparisonLabel: label);
                return;
            }
            var old = saved.DriverValues.ToDictionary(x => x.Id);
            var lines = new List<string>();
            foreach (var id in old.Keys.Union(overview.DriverValues.Keys))
            {
                var first = old.GetValueOrDefault(id);
                var now = overview.DriverValues.GetValueOrDefault(id);
                if (first?.Value == now?.Value && first?.Source == now?.Source) continue;
                lines.Add($"{NvApiInterop.DescribeSetting(id)}  {first?.Display ?? "Absent"} → {now?.Display ?? "Absent"}");
            }
            log.Report($"{label} · {lines.Count} differences" + Environment.NewLine + string.Join(Environment.NewLine, lines));
        }
        ReportChanges(original.Payload, "Original → current");
        if (overview.Applied is not null && overview.FromApplied > 0)
        {
            ReportChanges(overview.Applied, "Last applied → current");
        }
        return new($"Differences from original · {overview.FromOriginal}", true);
    }

    public static List<RestorePlan> ReviewRestore()
    {
        var live = NvApiInterop.ReadProfile();
        var choices = new List<RestorePlan> { RestorePlan.Create(Backups.Read().Payload, live) };
        try
        {
            if (Backups.ReadApplied() is { BeforeTune: not null, ChangedIds: { Length: > 0 } } applied)
                choices.Add(RestorePlan.Create(applied, live, undo: true));
        }
        catch (InvalidDataException)
        {
            // An unreadable applied backup must not prevent recovery from the original.
        }
        return choices;
    }

    public static ProfileResult Restore(RestorePlan review, IProgress<string> log)
    {
        var before = NvApiInterop.ReadProfile();
        var previous = review.Live.DriverValues!.ToDictionary(x => x.Id);
        var latest = before.DriverValues!.ToDictionary(x => x.Id);
        if (review.Targets.Any(x => previous[x.Id] != latest[x.Id]))
            throw new InvalidOperationException("The profile changed during review. Reopen Restore My Defaults.");
        log.Report(review.Title);
        var expected = before.Settings.ToDictionary(x => x.Id);
        var plan = review.Changes;
        foreach (var id in plan.Removals) expected.Remove(id);
        foreach (var setting in plan.Writes) expected[setting.Id] = setting;
        if (plan.Count != 0) NvApiInterop.ApplySeriesProfile(plan.Writes, plan.Removals, log);

        if (plan.Removals.Count > 0)
        {
            // Prefer inheritance. Only pin a value to CS2 if the inherited value itself changed.
            var inherited = NvApiInterop.ReadProfile();
            var fallback = RestorePlan.BuildChanges(review.Targets, inherited).Writes
                .Where(x => plan.Removals.Contains(x.Id)).ToList();
            if (fallback.Count > 0)
            {
                log.Report($"Inherited values changed. Restoring {fallback.Count} saved values for CS2 only.");
                foreach (var entry in fallback) expected[entry.Id] = entry;
                NvApiInterop.ApplySeriesProfile(fallback, [], log);
            }
        }
        return Verify(before, expected, log, restoreTargets: review.Targets);
    }

    private static ProfileResult Verify(BackupPayload previous,
        Dictionary<uint, SavedSettingEntry> expected, IProgress<string> log, TuneOptions? tuning = null,
        List<DriverValue>? restoreTargets = null)
    {
        var before = previous.Settings.ToDictionary(x => x.Id);
        log.Report("Reloading the profile to verify changes...");
        ProfileResult result;
        BackupPayload snapshot;
        try
        {
            snapshot = NvApiInterop.ReadProfile();
            if (!snapshot.ProfileExisted && (before.Count > 0 || expected.Count > 0))
            {
                throw new InvalidOperationException("CS2 profile was not found after saving.");
            }
            result = ProfileLog.Compare(before, snapshot.Settings.ToDictionary(x => x.Id), log, expected);
            if (restoreTargets is not null)
            {
                var actual = snapshot.DriverValues!.ToDictionary(x => x.Id);
                var differences = restoreTargets.Where(x => x.Source != "Inherit" &&
                    x.Value != actual[x.Id].Value).ToList();
                foreach (var target in differences)
                    log.Report($"0x{target.Id:X8} · Expected {target.Display}, read {actual[target.Id].Display}");
                if (differences.Count > 0)
                    return new($"Restore incomplete · {differences.Count} values differ. See log.", false);
            }
            snapshot = snapshot with
            {
                Options = tuning, BeforeTune = previous.BeforeTune, BeforeTuneUtc = previous.BeforeTuneUtc,
                ChangedIds = previous.ChangedIds
            };
        }
        catch (Exception ex)
        {
            log.Report($"Verification failed: {ex.Message}");
            return new ProfileResult("Could not verify the saved profile. Check the activity log.", false);
        }

        if (result.Verified && tuning.HasValue)
        {
            try
            {
                Backups.SaveApplied(snapshot);
                log.Report("Saved applied_cs2_backup.json. Original backup unchanged.");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                log.Report(ex.Message);
                return new("Driver settings verified, but the applied backup could not be saved.", false);
            }
        }
        return result;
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
