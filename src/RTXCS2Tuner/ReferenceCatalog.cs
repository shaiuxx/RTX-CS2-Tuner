using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace RTXCS2Tuner;

public sealed record ReferenceEntry(
    string IdHex,
    uint Id,
    string Name,
    string Tier,
    string Group,
    bool IsNonPublic,
    string AppliedDisplay,
    string StockDefault,
    List<string> Options,
    string Description,
    string MinDriver = "",
    uint MinDriverVersion = 0)
{
    public string VisibilityLabel => IsNonPublic ? "UNDOCUMENTED" : "PUBLIC / KNOWN";
    public bool HasMinDriver => MinDriverVersion > 0 && !string.IsNullOrWhiteSpace(MinDriver);
    public string DriverBadgeText => MinDriver;
    public string DriverRequirementLabel => MinDriverVersion >= 62124u
        ? "Driver 621.24+ required (621.40 recommended)"
        : MinDriverVersion > 0u
            ? "Driver 621+ recommended (absent in 591.44; 621.40 recommended)"
            : "Driver 570.00+";
    public string AppliedShort => Id == ProfileCatalog.UploadRingLimitSettingId
        ? "AUTO-BUS"
        : AppliedDisplay.Split([' ', '\n'], 2)[0];
}

public sealed record GroupDescriptor(string IndexCode, string Title, string ShortTitle, string Subtitle);

public sealed class SettingOptionRow
{
    public SettingOptionRow(string text, bool? forceApplied = null)
    {
        Text = text.Replace("[APPLIED]", "").Trim();
        IsApplied = forceApplied ?? text.Contains("[APPLIED]", StringComparison.OrdinalIgnoreCase);
    }

    public string Text { get; }
    public bool IsApplied { get; }
}

public sealed class PresetHexOption
{
    public PresetHexOption(SettingItemViewModel owner, ulong rawValue, bool isQword, string label, bool isPresetDefault)
    {
        Owner = owner;
        RawValue = rawValue;
        IsQword = isQword;
        HexText = isQword ? $"0x{rawValue:X16}" : $"0x{(uint)rawValue:X8}";
        Label = label;
        IsPresetDefault = isPresetDefault;
    }

    public SettingItemViewModel Owner { get; }
    public ulong RawValue { get; }
    public bool IsQword { get; }
    public string HexText { get; }
    public string Label { get; }
    public bool IsPresetDefault { get; }
}

public sealed class SettingItemViewModel : INotifyPropertyChanged
{
    private bool _isEnabled = true;
    private ulong _rawValue;
    private bool _isEditing;
    private bool _isDropdownOpen;
    private string _editDigits = "";
    private readonly Action _onToggled;

    public SettingItemViewModel(ReferenceEntry entry, ulong defaultRawValue, bool isQword, uint detectedDriverVersion, Action onToggled)
    {
        Entry = entry;
        DefaultRawValue = defaultRawValue;
        _rawValue = defaultRawValue;
        IsQword = isQword;
        DetectedDriverVersion = detectedDriverVersion;
        _onToggled = onToggled;
        PresetOptions = ParsePresetOptions(this, entry.Options, isQword, defaultRawValue);
    }

    private static List<PresetHexOption> ParsePresetOptions(SettingItemViewModel owner, List<string> rawOptions, bool isQword, ulong defaultRawValue)
    {
        var list = new List<PresetHexOption>();
        var seen = new HashSet<ulong>();
        foreach (string raw in rawOptions)
        {
            string clean = raw.Replace("[APPLIED]", "").Trim();
            int colon = clean.IndexOf(':');
            if (colon <= 0) continue;
            string hexPart = clean[..colon].Trim();
            string labelPart = clean[(colon + 1)..].Trim();
            if (hexPart.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                hexPart = hexPart[2..];
            }

            if (ulong.TryParse(hexPart, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong parsed) && seen.Add(parsed))
            {
                list.Add(new PresetHexOption(owner, parsed, isQword, labelPart, parsed == defaultRawValue));
            }
        }
        return list;
    }

    public ReferenceEntry Entry { get; }
    public uint Id => Entry.Id;
    public string IdHex => Entry.IdHex;
    public string Name => Entry.Name;
    public string Group => Entry.Group;
    public bool IsNonPublic => Entry.IsNonPublic;
    public bool HasDriverBadge => Entry.HasMinDriver;
    public string DriverBadgeText => Entry.DriverBadgeText;
    public uint DetectedDriverVersion { get; }
    public bool IsDriverBelowMin => Entry.MinDriverVersion > 0u && DetectedDriverVersion > 0u && DetectedDriverVersion < Entry.MinDriverVersion;
    public string DriverBadgeTooltip => IsDriverBelowMin
        ? $"Requires NVIDIA Driver {Entry.MinDriver} (621.40 recommended). Older drivers may store this entry without reading it."
        : $"Requires NVIDIA Driver {Entry.MinDriver} (621.40 recommended). Supported on your installed driver.";
    public bool IsQword { get; }
    public int MaxHexDigits => IsQword ? 16 : 8;
    public ulong DefaultRawValue { get; }
    public ulong RawValue => _rawValue;
    public List<PresetHexOption> PresetOptions { get; }
    public bool HasPresetOptions => PresetOptions.Count > 0;
    public bool IsCustom => _rawValue != DefaultRawValue;
    public string TargetHex => IsQword ? $"0x{_rawValue:X16}" : $"0x{(uint)_rawValue:X8}";
    public string HexDigits => IsQword ? $"{_rawValue:X16}" : $"{(uint)_rawValue:X8}";

    public string CurrentOptionLabel
    {
        get
        {
            var match = PresetOptions.FirstOrDefault(x => x.RawValue == _rawValue);
            return match is not null ? match.Label : "Custom hex";
        }
    }

    public string SubtitleLine => $"{IdHex}  ·  {CurrentOptionLabel}";

    public bool IsDropdownOpen
    {
        get => _isDropdownOpen;
        set
        {
            if (_isDropdownOpen == value) return;
            _isDropdownOpen = value;
            Notify(nameof(IsDropdownOpen));
        }
    }

    public bool IsEditing
    {
        get => _isEditing;
        set
        {
            if (_isEditing == value) return;
            _isEditing = value;
            Notify(nameof(IsEditing));
            Notify(nameof(IsNotEditing));
        }
    }

    public bool IsNotEditing => !_isEditing;

    public string EditDigits
    {
        get => _editDigits;
        set
        {
            if (_editDigits == value) return;
            _editDigits = value;
            Notify(nameof(EditDigits));
        }
    }

    public void BeginEdit()
    {
        IsDropdownOpen = false;
        EditDigits = HexDigits;
        IsEditing = true;
    }

    public void ApplyRawValue(ulong newValue)
    {
        IsDropdownOpen = false;
        IsEditing = false;
        if (newValue == _rawValue) return;
        _rawValue = newValue;
        NotifyValueChanged();
        _onToggled();
    }

    public bool CommitEdit()
    {
        if (!IsEditing) return false;
        string cleaned = (EditDigits ?? "").Trim();
        if (cleaned.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[2..];
        }

        bool valid;
        ulong parsed = _rawValue;
        if (cleaned.Length == 0)
        {
            valid = false;
        }
        else if (IsQword)
        {
            valid = ulong.TryParse(cleaned, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out parsed);
        }
        else
        {
            valid = uint.TryParse(cleaned, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint parsed32);
            parsed = parsed32;
        }

        IsEditing = false;
        if (valid && parsed != _rawValue)
        {
            _rawValue = parsed;
            NotifyValueChanged();
            _onToggled();
            return true;
        }

        return false;
    }

    public void CancelEdit()
    {
        IsEditing = false;
    }

    public void ResetToPreset()
    {
        IsDropdownOpen = false;
        IsEditing = false;
        if (_rawValue == DefaultRawValue) return;
        _rawValue = DefaultRawValue;
        NotifyValueChanged();
        _onToggled();
    }

    private void NotifyValueChanged()
    {
        Notify(nameof(RawValue));
        Notify(nameof(TargetHex));
        Notify(nameof(HexDigits));
        Notify(nameof(IsCustom));
        Notify(nameof(CurrentOptionLabel));
        Notify(nameof(SubtitleLine));
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value) return;
            _isEnabled = value;
            Notify(nameof(IsEnabled));
            _onToggled();
        }
    }

    public void SetSilently(bool enabled)
    {
        if (_isEnabled == enabled) return;
        _isEnabled = enabled;
        Notify(nameof(IsEnabled));
    }

    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class SettingGroupViewModel : INotifyPropertyChanged
{
    private readonly Action _onGroupToggled;

    public SettingGroupViewModel(GroupDescriptor descriptor, List<SettingItemViewModel> items, Action onGroupToggled)
    {
        IndexCode = descriptor.IndexCode;
        Title = descriptor.Title;
        ShortTitle = descriptor.ShortTitle;
        BaseSubtitle = descriptor.Subtitle;
        Items = items;
        _onGroupToggled = onGroupToggled;
    }

    public string IndexCode { get; }
    public string Title { get; }
    public string ShortTitle { get; }
    public string BaseSubtitle { get; }
    public List<SettingItemViewModel> Items { get; }
    public int TotalCount => Items.Count;
    public int EnabledCount => Items.Count(x => x.IsEnabled);
    public int CustomCount => Items.Count(x => x.IsCustom);
    public int Driver621Count => Items.Count(x => x.HasDriverBadge);
    public bool HasDriver621Items => Driver621Count > 0;
    public bool HasDriverWarning => Items.Any(x => x.IsDriverBelowMin);
    public string DriverTagText
    {
        get
        {
            if (Driver621Count == 0) return "";
            bool strict62124 = Items.Where(x => x.HasDriverBadge).All(x => x.Entry.MinDriverVersion >= 62124u);
            string ver = strict62124 ? "621.24+" : "621+";
            return $"·  {Driver621Count} on {ver}";
        }
    }
    public bool IsAnyEnabled => EnabledCount > 0;
    public string CountTag
    {
        get
        {
            string baseCount = EnabledCount == TotalCount
                ? $"{TotalCount} settings"
                : $"{EnabledCount} of {TotalCount} active";
            return CustomCount > 0 ? $"{baseCount} · {CustomCount} edited" : baseCount;
        }
    }
    public string SummaryLine => BaseSubtitle;

    public bool? IsChecked
    {
        get
        {
            if (Items.Count == 0 || EnabledCount == 0) return false;
            if (EnabledCount == Items.Count) return true;
            return null;
        }
        set
        {
            bool target = value == true;
            foreach (var item in Items)
            {
                item.SetSilently(target);
            }
            NotifyStateChanged();
            _onGroupToggled();
        }
    }

    public void NotifyStateChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EnabledCount)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CustomCount)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAnyEnabled)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CountTag)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SummaryLine)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

internal static class ReferenceCatalog
{
    private static List<ReferenceEntry>? _cached;

    public static readonly GroupDescriptor[] OrderedGroups =
    [
        new("01", "RTX Architecture & Tiled Cache", "RTX Architecture", "Per-gen tiled cache & L2 rules"),
        new("02", "NVIDIA Reflex & Sleep Pacing", "Reflex & Pacing", "Sleep floor, queue & spike pacing"),
        new("03", "G-SYNC & Variable Refresh Rate", "G-SYNC & VRR", "Variable refresh & fullscreen state"),
        new("04", "V-Sync & Display Presentation", "V-Sync & Display", "Sync policy, Smooth Motion & flips"),
        new("05", "DX11 Threading & Command Queue", "DX11 Threading", "Worker thread cap & command chunks"),
        new("06", "VRAM, Resizable BAR & Transfers", "VRAM & rBAR", "rBAR window, bus upload ring & CBC"),
        new("07", "GPU Power, Clocks & Boost", "Power & Clocks", "Max performance, P2 off & boost"),
        new("08", "Shader Compiler & Textures", "Shaders & Textures", "Disk cache, -O3 & texture filtering"),
        new("09", "Overlays, Telemetry & Filters", "Overlays & Filters", "Freestyle shim, telemetry & FXAA off")
    ];

    public static IReadOnlyList<ReferenceEntry> LoadAll()
    {
        if (_cached is not null) return _cached;
        var asm = Assembly.GetExecutingAssembly();
        string resourceName = asm.GetManifestResourceNames()
            .First(n => n.EndsWith("reference_data.json", StringComparison.OrdinalIgnoreCase));
        using Stream stream = asm.GetManifestResourceStream(resourceName)!;
        _cached = JsonSerializer.Deserialize<List<ReferenceEntry>>(stream) ?? [];
        return _cached;
    }

    public static bool AppliesToSeries(ReferenceEntry entry, RtxSeries series)
    {
        return series switch
        {
            RtxSeries.Series50 => entry.Tier is "RTX 50 Only" or "RTX 40 & 50" or "RTX 30 / 40 / 50" or "All RTX Series",
            RtxSeries.Series40 => entry.Tier is "RTX 40 Only" or "RTX 40 & 50" or "RTX 30 / 40 / 50" or "All RTX Series",
            RtxSeries.Series30 => entry.Tier is "RTX 30 Only" or "RTX 30 / 40 / 50" or "All RTX Series",
            RtxSeries.Series20 => entry.Tier is "RTX 20 Only" or "All RTX Series",
            _ => entry.Tier is "All RTX Series"
        };
    }

    public static List<SettingGroupViewModel> BuildGroupsForSeries(RtxSeries series, uint memoryBusBits, uint detectedDriverVersion, Action onStateChanged)
    {
        var allRef = LoadAll().ToDictionary(x => x.Id);
        RtxSeries effectiveSeries = series == RtxSeries.Unsupported ? RtxSeries.Series50 : series;
        var (dwords, qwords, _) = ProfileCatalog.BuildForSeries(effectiveSeries, memoryBusBits);

        var valuesById = new Dictionary<uint, (ulong Value, bool IsQword)>();
        foreach (var d in dwords) valuesById[d.Id] = (d.Value, false);
        foreach (var q in qwords) valuesById[q.Id] = (q.Value, true);

        var groups = new List<SettingGroupViewModel>();
        foreach (var desc in OrderedGroups)
        {
            var groupItems = new List<SettingItemViewModel>();
            SettingGroupViewModel? groupVm = null;
            foreach (var kvp in valuesById)
            {
                if (!allRef.TryGetValue(kvp.Key, out var refEntry)) continue;
                if (refEntry.Group != desc.Title) continue;
                groupItems.Add(new SettingItemViewModel(refEntry, kvp.Value.Value, kvp.Value.IsQword, detectedDriverVersion, () =>
                {
                    groupVm?.NotifyStateChanged();
                    onStateChanged();
                }));
            }
            groupItems = groupItems
                .OrderByDescending(x => x.HasDriverBadge)
                .ThenByDescending(x => x.IsNonPublic)
                .ThenBy(x => x.Name)
                .ToList();
            groupVm = new SettingGroupViewModel(desc, groupItems, onStateChanged);
            groups.Add(groupVm);
        }

        return groups;
    }
}
