using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace RTXCS2Tuner;

public partial class ReferenceWindow : Window
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly IReadOnlyList<ReferenceEntry> _allEntries;
    private uint _detectedBusBits;
    private uint _detectedDriverVersion;

    public ReferenceWindow(string? initialGroup = null, bool nonPublicOnly = false, uint detectedBusBits = 0, uint detectedDriverVersion = 0)
    {
        InitializeComponent();
        _detectedBusBits = detectedBusBits;
        _detectedDriverVersion = detectedDriverVersion;
        _allEntries = ReferenceCatalog.LoadAll();

        var groups = new List<string> { "All Optimization Groups (9)" };
        groups.AddRange(ReferenceCatalog.OrderedGroups.Select(g => g.Title));
        GroupCombo.ItemsSource = groups;
        GroupCombo.SelectedIndex = initialGroup is not null && groups.Contains(initialGroup)
            ? groups.IndexOf(initialGroup)
            : 0;

        if (nonPublicOnly)
        {
            FilterNonPublic.IsChecked = true;
        }

        ApplyFilters();
    }

    private void Window_SourceInitialized(object sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        int dark = 1;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
    }

    public void SelectNonPublicFilter()
    {
        FilterNonPublic.IsChecked = true;
        ApplyFilters();
        SelectSettingById(0x00C9983Du);
    }

    public void SelectSettingById(uint id)
    {
        for (int i = 0; i < ReferenceList.Items.Count; i++)
        {
            if (ReferenceList.Items[i] is ReferenceEntry entry && entry.Id == id)
            {
                ReferenceList.SelectedIndex = i;
                ReferenceList.ScrollIntoView(entry);
                break;
            }
        }
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        ApplyFilters();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        ApplyFilters();
    }

    private void GroupCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized) return;
        ApplyFilters();
    }

    private void ApplyFilters()
    {
        if (_allEntries is null || ReferenceList is null) return;

        IEnumerable<ReferenceEntry> query = _allEntries;

        if (FilterNonPublic.IsChecked == true)
        {
            query = query.Where(x => x.IsNonPublic);
        }
        else if (FilterDriver621.IsChecked == true)
        {
            query = query.Where(x => x.HasMinDriver);
        }
        else if (FilterRtx50.IsChecked == true)
        {
            query = query.Where(x => ReferenceCatalog.AppliesToSeries(x, RtxSeries.Series50));
        }
        else if (FilterRtx40.IsChecked == true)
        {
            query = query.Where(x => ReferenceCatalog.AppliesToSeries(x, RtxSeries.Series40));
        }
        else if (FilterRtx30.IsChecked == true)
        {
            query = query.Where(x => ReferenceCatalog.AppliesToSeries(x, RtxSeries.Series30));
        }
        else if (FilterRtx20.IsChecked == true)
        {
            query = query.Where(x => ReferenceCatalog.AppliesToSeries(x, RtxSeries.Series20));
        }

        if (GroupCombo.SelectedIndex > 0 && GroupCombo.SelectedItem is string selectedGroup)
        {
            query = query.Where(x => x.Group == selectedGroup);
        }

        string search = SearchBox.Text.Trim();
        if (search.Length > 0)
        {
            query = query.Where(x =>
                x.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                x.IdHex.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                x.Group.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                x.Description.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                x.Options.Any(o => o.Contains(search, StringComparison.OrdinalIgnoreCase)));
        }

        var list = query.ToList();
        ReferenceList.ItemsSource = list;
        CountBadgeText.Text = $"{list.Count} of {_allEntries.Count} shown";

        if (list.Count > 0)
        {
            ReferenceList.SelectedIndex = 0;
        }
    }

    public void UpdateHardwareContext(uint busBits, uint driverVersion)
    {
        _detectedBusBits = busBits;
        _detectedDriverVersion = driverVersion;
        RefreshSelectedDetail();
    }

    private void ReferenceList_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshSelectedDetail();

    private void RefreshSelectedDetail()
    {
        if (ReferenceList.SelectedItem is not ReferenceEntry item) return;

        DetailTitleText.Text = item.Name;
        DetailHexText.Text = item.IdHex;
        DetailTierText.Text = item.Tier;
        DetailGroupText.Text = item.Group;
        string baseBadge = item.IsNonPublic ? "Undocumented" : "Documented Setting";
        string drvSuffix = item.HasMinDriver
            ? $"  ·  {item.DriverRequirementLabel}"
            : item.IsNonPublic
                ? "  ·  Not exposed in NVIDIA Profile Inspector"
                : "";
        if (item.HasMinDriver && _detectedDriverVersion > 0 && _detectedDriverVersion < item.MinDriverVersion)
        {
            drvSuffix += $"  ·  Installed {NvApiInterop.FormatDriverVersion(_detectedDriverVersion)} is older";
        }
        DetailBadgeText.Text = baseBadge + drvSuffix;
        if (item.Id == ProfileCatalog.UploadRingLimitSettingId && _detectedBusBits > 0)
        {
            uint liveRing = ProfileCatalog.ComputeUploadRingLimitBytes(_detectedBusBits);
            DetailAppliedText.Text = $"0x{liveRing:X8} ({_detectedBusBits}-bit)\n{item.AppliedDisplay}";
            string matchHex = $"0x{liveRing:X8}";
            DetailOptionsList.ItemsSource = item.Options
                .Select(o => new SettingOptionRow(o, o.StartsWith(matchHex, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }
        else
        {
            DetailAppliedText.Text = item.AppliedDisplay;
            DetailOptionsList.ItemsSource = item.Options.Select(o => new SettingOptionRow(o)).ToList();
        }
        DetailDefaultText.Text = item.StockDefault;
        DetailDescText.Text = item.Description;
    }
}
