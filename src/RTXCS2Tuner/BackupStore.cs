using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RTXCS2Tuner;

internal sealed record DriverValue(uint Id, string Name, string Source, SavedSettingEntry? Value)
{
    [JsonIgnore]
    public string Display => Value is null ? Source : $"{ProfileLog.Format(Value)} ({Source})";
}

internal sealed record BackupPayload(
    [property: JsonRequired] DateTimeOffset CreatedUtc,
    [property: JsonRequired] bool ProfileExisted,
    [property: JsonRequired] List<SavedSettingEntry> Settings)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TuneOptions? Options { get; init; }
    public List<DriverValue>? DriverValues { get; init; }
    public DateTimeOffset? DriverValuesUtc { get; init; }
    public uint[]? ChangedIds { get; init; }
    public List<DriverValue>? BeforeTune { get; init; }
    public DateTimeOffset? BeforeTuneUtc { get; init; }
    public bool Pending { get; init; }
}

internal sealed record InitialBackup(BackupPayload Payload, string FilePath, string Status)
{
    public string Description =>
        $"Original backup · {Payload.CreatedUtc.LocalDateTime:yyyy-MM-dd HH:mm:ss} · Overrides: {Payload.Settings.Count}" +
        (Payload.DriverValues is null ? " · Legacy" : $" · Entries: {Payload.DriverValues.Count}");
}

internal sealed class BackupStore(string primaryPath, string appliedPath, string? legacyRecoveryPath = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    // Existing installations may have a recovery copy. Never repurpose it as an applied profile.
    public InitialBackup Initialize(Func<BackupPayload> capture, bool upgradeLegacy = false)
    {
        bool created = false;
        if (!File.Exists(primaryPath) && !File.Exists(legacyRecoveryPath) && !File.Exists(appliedPath))
        {
            var original = capture();
            Validate(original, initial: true);
            created = WriteSnapshot(primaryPath, original, replace: false);
        }

        var backup = Read();
        // The older format saved only user overrides. Never infer old global values from a tuned profile.
        if (upgradeLegacy && !created && backup.Payload.DriverValues is null && backup.FilePath == primaryPath &&
            !File.Exists(appliedPath))
        {
            var current = capture();
            if (current.DriverValues is not null && current.ProfileExisted == backup.Payload.ProfileExisted &&
                current.Settings.OrderBy(x => x.Id).SequenceEqual(backup.Payload.Settings.OrderBy(x => x.Id)))
            {
                var enriched = backup.Payload with
                {
                    DriverValues = current.DriverValues, DriverValuesUtc = current.CreatedUtc
                };
                Validate(enriched, initial: true);
                WriteSnapshot(primaryPath, enriched, replace: true);
                return Read() with { Status = "Original overrides preserved. Added today's driver values." };
            }
        }
        return created && backup.FilePath == primaryPath
            ? backup with { Status = "Created the original backup." }
            : backup;
    }

    public BackupPayload? ReadApplied()
    {
        if (!File.Exists(appliedPath)) return null;
        return TryRead(appliedPath, initial: false)
            ?? throw new InvalidDataException("The last applied backup is invalid.");
    }

    // Keep the pre-write state on disk even if a save or verification is interrupted.
    public BackupPayload PrepareTune(BackupPayload live, TuningPlan plan)
    {
        var pending = live with
        {
            Pending = true, BeforeTune = live.DriverValues, BeforeTuneUtc = live.CreatedUtc,
            ChangedIds = plan.Writes.Select(x => x.Id).Concat(plan.Removals).ToArray()
        };
        SaveApplied(pending);
        return pending;
    }

    public void SaveApplied(BackupPayload verified)
    {
        Validate(verified, initial: false);
        WriteSnapshot(appliedPath, verified, replace: true);
    }

    private static void ValidateValues(List<DriverValue>? values)
    {
        if (values is null) return;
        if (values.Any(v => v is null || v.Id == 0 || string.IsNullOrWhiteSpace(v.Source) ||
            (v.Value is null ? v.Source is not ("Not set" or "No profile") :
             v.Id != v.Value.Id || !HasValue(v.Value))) ||
            values.DistinctBy(x => x.Id).Count() != values.Count ||
            ProfileCatalog.AllIds.Except(values.Select(v => v.Id)).Any())
            throw new InvalidDataException("Incomplete driver settings in backup.");
    }

    public InitialBackup Read()
    {
        var primary = TryRead(primaryPath, initial: true);
        var recovery = legacyRecoveryPath is null ? null : TryRead(legacyRecoveryPath, initial: true);
        if (legacyRecoveryPath is not null && recovery is not null && (primary is null || recovery.CreatedUtc < primary.CreatedUtc))
        {
            return new(recovery, legacyRecoveryPath, "Using the original recovery copy. Primary backup missing, invalid or newer.");
        }
        if (primary is null)
        {
            throw new InvalidDataException("No valid original backup. Check the backup files before tuning or restoring.");
        }
        if (recovery is not null && recovery.CreatedUtc == primary.CreatedUtc &&
            (primary.ProfileExisted != recovery.ProfileExisted || !primary.Settings.SequenceEqual(recovery.Settings)))
        {
            throw new InvalidDataException("Backup copies disagree. Both files were preserved. Check them before restoring.");
        }

        string status = recovery is null && File.Exists(legacyRecoveryPath)
            ? "Using the original backup. The recovery copy is invalid."
            : "Reusing the original backup. No settings were captured.";
        return new(primary, primaryPath, status);
    }

    private static BackupPayload? TryRead(string path, bool initial)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var payload = JsonSerializer.Deserialize<BackupPayload>(File.ReadAllBytes(path));
            Validate(payload, initial);
            return payload;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or FileNotFoundException)
        {
            return null;
        }
    }

    private static void Validate(BackupPayload? payload, bool initial)
    {
        if (payload?.Settings is null || payload.CreatedUtc == default ||
            (!payload.ProfileExisted && payload.Settings.Count != 0) ||
            payload.Settings.Any(x => x is null || x.Id == 0 || !HasValue(x)) ||
            payload.Settings.DistinctBy(x => x.Id).Count() != payload.Settings.Count)
        {
            throw new InvalidDataException("Invalid CS2 backup data.");
        }

        if (initial && (payload.Options is not null || ProfileCatalog.LooksTuned(payload.Settings)))
        {
            throw new InvalidDataException("CS2 appears to be tuned already. Recover the original backup file before tuning.");
        }
        ValidateValues(payload.DriverValues);
        ValidateValues(payload.BeforeTune);
        if (payload.ChangedIds is not null && (payload.BeforeTune is null ||
            payload.ChangedIds.Except(ProfileCatalog.AllIds).Any()))
            throw new InvalidDataException("Invalid change list.");
        if (payload.DriverValues is not null &&
            !payload.DriverValues.Where(x => x.Source == "CS2").Select(x => x.Value!).OrderBy(x => x.Id)
                .SequenceEqual(payload.Settings.OrderBy(x => x.Id)))
            throw new InvalidDataException("The saved CS2 overrides disagree with the driver snapshot.");
    }

    private static bool HasValue(SavedSettingEntry setting) => (DrsValueType)setting.Type switch
    {
        DrsValueType.Dword => setting.Dword.HasValue,
        DrsValueType.Qword => setting.Qword.HasValue,
        DrsValueType.AnsiString or DrsValueType.UnicodeString => setting.Text is not null,
        DrsValueType.Binary => setting.BinaryBase64 is { } data &&
            Convert.TryFromBase64String(data, new byte[4096], out _),
        _ => false
    };

    private static bool WriteSnapshot(string path, BackupPayload payload, bool replace)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tempPath, JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions));
            File.Move(tempPath, path, overwrite: replace);
            return true;
        }
        catch (IOException) when (!replace && File.Exists(path))
        {
            // Another instance won the first-launch race. Read its backup.
            return false;
        }
        finally
        {
            File.Delete(tempPath);
        }
    }
}
