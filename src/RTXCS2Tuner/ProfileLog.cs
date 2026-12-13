using System.Text;
using System.Text.Json;

namespace RTXCS2Tuner;

internal sealed record ProfileResult(string Summary, bool Verified);

internal static class ProfileLog
{
    public static ProfileResult Compare(
        IReadOnlyDictionary<uint, SavedSettingEntry> before,
        IReadOnlyDictionary<uint, SavedSettingEntry> after,
        IProgress<string> log,
        IReadOnlyDictionary<uint, SavedSettingEntry>? expected = null,
        string comparisonLabel = "original → current")
    {
        var changes = new StringBuilder();
        var warnings = new StringBuilder();
        int added = 0, updated = 0, removed = 0, mismatches = 0;

        var ids = before.Keys.Union(after.Keys);
        if (expected is not null) ids = ids.Union(expected.Keys);
        foreach (uint id in ids)
        {
            var oldValue = before.GetValueOrDefault(id);
            var saved = after.GetValueOrDefault(id);
            var target = expected is null ? saved : expected.GetValueOrDefault(id);
            if (oldValue == saved && saved == target) continue;

            string name = NvApiInterop.DescribeSetting(id);
            if (oldValue != saved)
            {
                if (oldValue is null) added++;
                else if (saved is null) removed++;
                else updated++;
                changes.AppendLine($"{name}  {Format(oldValue)} → {Format(saved)}");
            }

            if (saved != target)
            {
                mismatches++;
                warnings.AppendLine($"{name}  Expected {Format(target)}, read {Format(saved)}");
            }
        }

        string heading = expected is null ? $"CS2 overrides · {comparisonLabel}" : "CS2 overrides · before → after";
        log.Report(changes.Length > 0
            ? heading + Environment.NewLine + changes.ToString().TrimEnd()
            : expected is null
                ? "The current overrides match the backup."
                : "No overrides changed. Use Compare backup to see earlier changes.");
        if (mismatches > 0)
        {
            log.Report("Verification warnings" + Environment.NewLine + warnings.ToString().TrimEnd());
        }

        string summary = $"{added} added · {updated} updated · {removed} removed";
        if (expected is null) return new ProfileResult($"Since backup · {summary}", true);
        return mismatches == 0
            ? new ProfileResult($"Verified · {summary}", true)
            : new ProfileResult($"{summary} · {mismatches} unverified", false);
    }

    public static string Format(SavedSettingEntry? entry) => entry switch
    {
        null => "no override",
        { Dword: uint value } => $"0x{value:X8}",
        { Qword: ulong value } => $"0x{value:X16}",
        { Text: string text } => JsonSerializer.Serialize(text),
        { BinaryBase64: string data } => $"base64({data})",
        _ => $"type {entry.Type}"
    };
}
