namespace RTXCS2Tuner;

public enum RtxSeries
{
    Unsupported = 0,
    Series20 = 20,
    Series30 = 30,
    Series40 = 40,
    Series50 = 50
}

internal readonly record struct DwordEntry(uint Id, uint Value);
internal readonly record struct QwordEntry(uint Id, ulong Value);

internal readonly record struct TuneOptions(bool KeepReflex, bool KeepGsync, uint[]? SkippedIds = null)
{
    public bool Preserves(uint id) => PreservesGroup(id) || SkippedIds?.Contains(id) == true;

    public bool PreservesGroup(uint id) => id switch
    {
        // Low latency mode, experimental flags, ultra low latency and the render queue.
        0x0005F543 or 0x0045AB1F or 0x10835000 or 0x007BA09E => KeepReflex,
        // NVAPI VRR feature, overlay, request, app overrides, mode and VRR control.
        0x1094F157 or 0x1095F16F or 0x1094F1F7 or 0x10A879CF or
        0x10A879AC or 0x1194F158 or 0x10A879CE => KeepGsync,
        _ => false
    };
}

internal sealed record TuningTarget(uint Id, SavedSettingEntry? Value);

internal sealed record TuningPlan(List<SavedSettingEntry> Writes, List<uint> Removals)
{
    public int Count => Writes.Count + Removals.Count;

    public static TuningPlan Create(RtxSeries series, TuneOptions options,
        IReadOnlyDictionary<uint, SavedSettingEntry> current)
    {
        var plan = new TuningPlan([], []);
        foreach (var target in ProfileCatalog.Targets(series))
        {
            if (options.Preserves(target.Id) || current.GetValueOrDefault(target.Id) == target.Value) continue;
            if (target.Value is null) plan.Removals.Add(target.Id);
            else plan.Writes.Add(target.Value);
        }
        return plan;
    }
}

internal static class ProfileCatalog
{
    // Targets include resets for all other generations, so every series covers the same IDs.
    public static IEnumerable<uint> AllIds => Enum.GetValues<RtxSeries>()
        .Where(series => series != RtxSeries.Unsupported)
        .SelectMany(series => Targets(series)).Select(x => x.Id).Distinct().Order();

    // Names adapted from the NVIDIA Profile Inspector settings reference (see README).
    // Driver labels take precedence. Never assign a guessed purpose to a private ID.
    public static string FallbackName(uint id) => id switch
    {
        0x0005F511 => "DirectX 10 asynchronous processing",
        0x0005F512 => "DirectX 10 asynchronous presentation",
        0x0005F543 => "Low latency mode",
        0x0007FBB6 => "Large virtual address space",
        0x0012FA6F => "Push buffer memory heap",
        0x0013FEC2 => "Staging cache size",
        0x001ABC0F => "Shader heap address reservation",
        0x0021F8D9 => "Shader compiler · RelaxConvBlockDef",
        0x0045AB1F => "Low latency flags",
        0x00524621 => "GPU subchannel cache invalidation",
        0x005F5A32 => "Async10 · NVAPI mode",
        0x005F5A33 => "Async10 · Out-of-order query limit",
        0x006B76AF => "Color buffer compression heuristics",
        0x006EA977 => "Device thread queue size",
        0x0085F725 => "Color compression",
        0x0085F726 => "Buffer compression override",
        0x0092D8B9 => "GPU pixel shader constant folding",
        0x00A4F311 => "Pixel shader constant folding control",
        0x00C63A79 => "GPU command size limit",
        0x00C96F61 => "User-mode driver metering",
        0x00DB3853 => "System memory copy cache",
        0x00DB3858 => "GPU upload buffer size",
        0x00EA83C5 => "DirectX pixel shader surface placement",
        0x00FCACB0 => "Pipelined synchronous copy",
        0x104B6CA4 => "Tiled cache · L2 usage",
        0x105E2A1D => "CPU expression modes",
        0x10834F05 => "Frame rate monitoring",
        0x10834F06 => "Frame rate monitor overrides",
        0x10834FEE => "Frame rate limiter",
        0x10834FFE => "Platform boost",
        0x10835000 => "Ultra low latency",
        0x10835018 => "Dynamic frame rate",
        0x10C158AD => "Compute performance indicator",
        0x50166C5E => "CUDA · Force P2 power state",
        0x50778991 => "CUDA · Manual clock boost",
        0x80857A28 => "Vertical sync behavior flags",
        0x000F00BA => "Resizable BAR",
        0x000F00BB => "Resizable BAR options",
        0x000F00FF => "Resizable BAR memory limit",
        0x00FC7620 => "Constant expression optimization",
        0xB0D384C0 => "Smooth Motion",
        0x00523DE2 => "Undocumented RTX 20 override",
        0x0019104B => "Undocumented RTX 30 override",
        0x00212301 => "Undocumented RTX 40 override",
        0x0034BA23 or 0x0052ACAB or 0x00ABAE7E => "Undocumented RTX 50 override",
        _ => "Undocumented driver setting"
    };

    // A null target clears a CS2 override. Unchecked targets are skipped in either direction.
    public static IEnumerable<TuningTarget> Targets(RtxSeries series)
    {
        if (series == RtxSeries.Unsupported) throw new InvalidOperationException("Unsupported GPU series.");
        var (dwords, qwords, excluded) = BuildForSeries(series);
        foreach (var entry in dwords)
            yield return new(entry.Id, new(entry.Id, (int)DrsValueType.Dword, Dword: entry.Value));
        foreach (var entry in qwords)
            yield return new(entry.Id, new(entry.Id, (int)DrsValueType.Qword, Qword: entry.Value));
        foreach (uint id in excluded)
            yield return new(id, null);
    }

    private static readonly DwordEntry[] BaseEntries =
    [
        new(0x0005F511u, 0x00000001u),
        new(0x0005F512u, 0x53855200u),
        new(0x0005F543u, 0x00000002u),
        new(0x0007FBB6u, 0x00000001u),
        new(0x0012FA6Fu, 0x00000001u),
        new(0x0013FEC2u, 0x00000000u),
        new(0x00198FFFu, 0x00000001u),
        new(0x0019BB68u, 0x00000001u),
        new(0x001ABC0Fu, 0x80000000u),
        new(0x0021F8D9u, 0x00000001u),
        new(0x002ECAF2u, 0x00000000u),
        new(0x0045AB1Fu, 0x00000008u),
        new(0x00524621u, 0xC000001Fu),
        new(0x005F5A32u, 0x00000001u),
        new(0x005F5A33u, 0x00000000u),
        new(0x005F5A34u, 0xFFFFFFFFu),
        new(0x00638E8Fu, 0x00000000u),
        new(0x0064B541u, 0x00000001u),
        new(0x006B76AFu, 0x00000002u),
        new(0x006EA977u, 0x00040000u),
        new(0x007BA09Eu, 0x00000001u),
        new(0x0085F725u, 0x25558997u),
        new(0x0085F726u, 0x25558997u),
        new(0x0092D8B9u, 0x00000005u),
        new(0x00A4F311u, 0x79292610u),
        new(0x00A879CFu, 0x08416747u),
        new(0x00C63A79u, 0x00000001u),
        new(0x00C96F61u, 0x00000000u),
        new(0x00C9983Cu, 0x00000001u),
        new(0x00C9983Du, 0x00000001u),
        new(0x00CE2691u, 0x00000014u),
        new(0x00D04375u, 0x00000005u),
        new(0x00DB3853u, 0x00000003u),
        new(0x00DB3858u, 0x00000001u),
        new(0x00E73211u, 0x00000001u),
        new(0x00EA83C5u, 0x83B7BC1Au),
        new(0x00EFFEDFu, 0x00000003u),
        new(0x00FCACB0u, 0x00000001u),
        new(0x10085BCFu, 0x00000000u),
        new(0x101E61A9u, 0x00000001u),
        new(0x10255BA6u, 0x07000002u),
        new(0x10299831u, 0x00000064u),
        new(0x1033E151u, 0x00000000u),
        new(0x1033E152u, 0x00000000u),
        new(0x1033E153u, 0x00000064u),
        new(0x1034CB89u, 0x00000000u),
        new(0x1035DB89u, 0x00000000u),
        new(0x103BCCB5u, 0x00000000u),
        new(0x10444444u, 0x00000000u),
        new(0x104554B6u, 0x00000000u),
        new(0x104B6CA4u, 0x3F800000u),
        new(0x104E4C57u, 0x00000010u),
        new(0x1057EB71u, 0x00000001u),
        new(0x105D1715u, 0x00000000u),
        new(0x105D1716u, 0x00000000u),
        new(0x105E2A1Du, 0x00000000u),
        new(0x1075D972u, 0x00000000u),
        new(0x10795518u, 0x00000000u),
        new(0x107D639Du, 0x00000000u),
        new(0x10834F05u, 0x00000000u),
        new(0x10834F06u, 0x00000000u),
        new(0x10834FEEu, 0xF0A02000u),
        new(0x10834FFEu, 0x00000000u),
        new(0x10835000u, 0x00000001u),
        new(0x10835018u, 0x00000000u),
        new(0x10882C19u, 0x00100000u),
        new(0x108BB786u, 0x00000005u),
        new(0x108BB787u, 0x00000002u),
        new(0x108BB791u, 0x00000000u),
        new(0x108BB792u, 0x0000000Au),
        new(0x108BB793u, 0x00000005u),
        new(0x1094F157u, 0x00000000u),
        new(0x1094F1F7u, 0x00000000u),
        new(0x1095F16Fu, 0x00000000u),
        new(0x109B7DB3u, 0x00000000u),
        new(0x10A879ACu, 0x00000001u),
        new(0x10A879CEu, 0x00000000u),
        new(0x10A879CFu, 0x00000001u),
        new(0x10C158ADu, 0x00000000u),
        new(0x10D2BB16u, 0x00000000u),
        new(0x10E41E06u, 0x00000000u),
        new(0x10F0F7A8u, 0x00000BB8u),
        new(0x10F2D578u, 0x00000000u),
        new(0x10F57A39u, 0x00000000u),
        new(0x10F9DC80u, 0x80000000u),
        new(0x10F9DC84u, 0x00000200u),
        new(0x1194F158u, 0x00000000u),
        new(0x208E55E3u, 0x00000001u),
        new(0x50166C5Eu, 0x00000000u),
        new(0x50778991u, 0x00000001u),
        new(0x80857A28u, 0x00000000u),
    ];

    private static readonly DwordEntry[] Series30PlusDwordEntries =
    [
        new(0x000BC863u, 0x00000000u),
        new(0x000F00BAu, 0x00000001u),
        new(0x000F00BBu, 0x00000001u),
    ];

    private static readonly QwordEntry[] Series30PlusQwordEntries =
    [
        new(0x000F00FFu, 0x0000000040000000UL),
    ];

    private static readonly DwordEntry[] Series40PlusDwordEntries =
    [
        new(0x00FC7620u, 0x00000001u),
        new(0xB0D384C0u, 0x00000000u),
    ];

    private static readonly DwordEntry[] Series20ExactDwordEntries =
    [
        new(0x00523DE2u, 0x04040101u),
    ];

    private static readonly DwordEntry[] Series30ExactDwordEntries =
    [
        new(0x0019104Bu, 0x04040101u),
    ];

    private static readonly DwordEntry[] Series40ExactDwordEntries =
    [
        new(0x00212301u, 0x04040101u),
    ];

    private static readonly DwordEntry[] Series50ExactDwordEntries =
    [
        new(0x0034BA23u, 0x00000001u),
        new(0x0052ACABu, 0x04040101u),
        new(0x00ABAE7Eu, 0x00000001u),
    ];

    private static readonly uint[] AlwaysClearedIds =
    [
        0x00523DDFu,
        0x00688634u,
    ];

    public static bool LooksTuned(IReadOnlyList<SavedSettingEntry> settings)
    {
        // Ignore optional groups so a preset with both checkboxes enabled is still detected.
        var keepBoth = new TuneOptions(true, true);
        var required = BaseEntries.Where(x => !keepBoth.Preserves(x.Id)).ToArray();
        int threshold = (int)Math.Ceiling(required.Length * 0.90);
        if (settings.Count < threshold) return false;
        var values = settings.ToDictionary(x => x.Id);
        return required.Count(x => values.TryGetValue(x.Id, out var entry) && entry.Dword == x.Value) >= threshold;
    }

    public static (IReadOnlyList<DwordEntry> Dwords, IReadOnlyList<QwordEntry> Qwords, IReadOnlyList<uint> ExcludedIds) BuildForSeries(RtxSeries series)
    {
        var dwords = new List<DwordEntry>(BaseEntries.Length + 10);
        var qwords = new List<QwordEntry>(1);
        var excluded = new List<uint>(16);

        dwords.AddRange(BaseEntries);
        excluded.AddRange(AlwaysClearedIds);

        if (series >= RtxSeries.Series30)
        {
            dwords.AddRange(Series30PlusDwordEntries);
            qwords.AddRange(Series30PlusQwordEntries);
        }
        else
        {
            foreach (var item in Series30PlusDwordEntries) excluded.Add(item.Id);
            foreach (var item in Series30PlusQwordEntries) excluded.Add(item.Id);
        }

        if (series >= RtxSeries.Series40)
        {
            dwords.AddRange(Series40PlusDwordEntries);
        }
        else
        {
            foreach (var item in Series40PlusDwordEntries) excluded.Add(item.Id);
        }

        AddExactOrExclude(dwords, excluded, Series20ExactDwordEntries, series == RtxSeries.Series20);
        AddExactOrExclude(dwords, excluded, Series30ExactDwordEntries, series == RtxSeries.Series30);
        AddExactOrExclude(dwords, excluded, Series40ExactDwordEntries, series == RtxSeries.Series40);
        AddExactOrExclude(dwords, excluded, Series50ExactDwordEntries, series == RtxSeries.Series50);

        return (dwords, qwords, excluded);
    }

    private static void AddExactOrExclude(List<DwordEntry> target, List<uint> excluded, DwordEntry[] entries, bool include)
    {
        if (include)
        {
            target.AddRange(entries);
        }
        else
        {
            foreach (var item in entries) excluded.Add(item.Id);
        }
    }
}
