namespace RTXCS2Tuner;

internal sealed record RestorePlan(string Title, BackupPayload Live, List<DriverValue> Targets, TuningPlan Changes)
{
    public static RestorePlan Create(BackupPayload backup, BackupPayload live, bool undo = false)
    {
        var ids = undo ? backup.ChangedIds! : ProfileCatalog.AllIds;
        var saved = (undo ? backup.BeforeTune : backup.DriverValues)?.ToDictionary(x => x.Id);
        var legacy = backup.Settings.ToDictionary(x => x.Id);
        var targets = new List<DriverValue>();
        foreach (uint id in ids)
        {
            if (saved is not null) targets.Add(saved[id]);
            else
            {
                var value = legacy.GetValueOrDefault(id);
                targets.Add(new(id, NvApiInterop.SettingName(id), value is null ? "Inherit" : "CS2", value));
            }
        }

        string title = undo ? $"Before last tune · {backup.BeforeTuneUtc?.LocalDateTime:g}"
            : $"Original backup · {backup.CreatedUtc.LocalDateTime:g}";
        if (!undo && backup.DriverValuesUtc is { } captured)
            title += $" · Driver values from {captured.LocalDateTime:g}";
        return new(title, live, targets, BuildChanges(targets, live));
    }

    public static TuningPlan BuildChanges(List<DriverValue> targets, BackupPayload live)
    {
        var plan = new TuningPlan([], []);
        var current = live.DriverValues!.ToDictionary(x => x.Id);
        foreach (var target in targets)
        {
            var now = current[target.Id];
            if (target.Source == "CS2")
            {
                if (now.Source != "CS2" || now.Value != target.Value) plan.Writes.Add(target.Value!);
            }
            else if (now.Source == "CS2")
                plan.Removals.Add(target.Id);
            else if (target.Value is not null && target.Value != now.Value)
                plan.Writes.Add(target.Value);
        }
        return plan;
    }

    public string Preview()
    {
        var current = Live.DriverValues!.ToDictionary(x => x.Id);
        var ids = Changes.Writes.Select(x => x.Id).Concat(Changes.Removals).ToHashSet();
        string header = ids.Count == 0 ? "No changes needed." : "CHANGES · Current → Saved";
        var changes = Targets.Where(x => ids.Contains(x.Id)).Select(x =>
            $"{x.Name} (0x{x.Id:X8}){Environment.NewLine}{current[x.Id].Display} → {x.Display}");
        var unchanged = Targets.Where(x => !ids.Contains(x.Id)).Select(x =>
            $"{x.Name} (0x{x.Id:X8}){Environment.NewLine}{x.Display}");
        var sections = new List<string> { header };
        sections.AddRange(changes);
        if (unchanged.Any())
        {
            sections.Add("NO WRITE · Saved values");
            sections.AddRange(unchanged);
        }
        return string.Join(Environment.NewLine + Environment.NewLine, sections);
    }
}
