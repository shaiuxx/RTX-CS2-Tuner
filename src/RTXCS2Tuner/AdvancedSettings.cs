using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace RTXCS2Tuner;

internal sealed class SettingChoice : INotifyPropertyChanged
{
    public uint Id { get; }
    public string Name { get; }
    public string Detail { get; }
    public bool Included { get; private set; } = true;
    public bool Editable { get; private set; } = true;
    public bool Pending => Included && _different;
    public string Status => !Editable ? "Protected" : !Included ? "Skipped" :
        !_different ? "Unchanged" : _clear ? "Remove" : "Set";
    private readonly bool _different;
    private readonly bool _clear;

    public SettingChoice(TuningTarget target, DriverValue current)
    {
        Id = target.Id;
        Name = Id switch
        {
            0x10A879AC => "G-SYNC · Application request",
            0x10A879CF => "G-SYNC · Application override",
            _ => current.Name
        };
        if (new TuneOptions(true, false).PreservesGroup(Id)) Name = $"Reflex · {Name}";
        if (new TuneOptions(false, true).PreservesGroup(Id) && !Name.Contains("G-SYNC"))
            Name = $"G-SYNC · {Name}";
        _different = (current.Source == "CS2" ? current.Value : null) != target.Value;
        _clear = target.Value is null;
        Detail = $"0x{Id:X8}   {current.Display} → {ProfileLog.Format(target.Value)}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Update(TuneOptions options)
    {
        bool included = !options.Preserves(Id);
        bool editable = !options.PreservesGroup(Id);
        if (included == Included && editable == Editable) return;
        Included = included;
        Editable = editable;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}

public partial class MainWindow
{
    private readonly HashSet<uint> _skipped = [];
    private List<SettingChoice> _choices = [];
    private double _compactWidth, _compactHeight;
    private double _compactLeft, _compactTop;

    private void LoadChoices(RtxSeries series, IReadOnlyDictionary<uint, DriverValue> current)
    {
        _choices = ProfileCatalog.Targets(series)
            .Select(t => new SettingChoice(t, current[t.Id]))
            .OrderBy(x => x.Name.StartsWith("Undocumented", StringComparison.Ordinal))
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Id)
            .ToList();
        FilterChoices();
    }

    private void FilterChoices()
    {
        string query = SettingSearch.Text.Trim().Replace("-", "");
        SettingsList.ItemsSource = _choices.Where(choice =>
            choice.Name.Replace("-", "").Contains(query, StringComparison.OrdinalIgnoreCase)
            || $"0x{choice.Id:X8}".Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        UpdateSelectionCount();
    }

    private void UpdateChoices(TuneOptions options)
    {
        foreach (var choice in _choices) choice.Update(options);
        UpdateSelectionCount();
    }

    private void UpdateSelectionCount()
    {
        int visible = SettingsList.Items.Count;
        int selected = _choices.Count(x => x.Included);
        SelectionCount.Text = $"{selected} of {_choices.Count} enabled" +
            (visible == _choices.Count ? "" : $" · {visible} shown");
        EmptySearch.Visibility = visible == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SettingSearch_Changed(object sender, TextChangedEventArgs e)
    {
        if (SettingsList is null) return;
        FilterChoices();
        SettingsScroll.ScrollToTop();
    }

    private void Setting_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: SettingChoice choice } box || !choice.Editable) return;
        if (box.IsChecked == true) _skipped.Remove(choice.Id);
        else _skipped.Add(choice.Id);
        UpdatePreview();
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e) => SelectVisible(true);
    private void SelectNone_Click(object sender, RoutedEventArgs e) => SelectVisible(false);

    private void SelectVisible(bool include)
    {
        foreach (SettingChoice choice in SettingsList.Items)
        {
            if (!choice.Editable) continue;
            if (include) _skipped.Remove(choice.Id);
            else _skipped.Add(choice.Id);
        }
        UpdatePreview();
    }

    private void AdvancedToggle_Click(object sender, RoutedEventArgs e)
    {
        bool open = AdvancedPanel.Visibility != Visibility.Visible;
        if (open)
        {
            _compactWidth = Width;
            _compactLeft = Left;
        }
        AdvancedPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        AdvancedColumn.Width = open ? new GridLength(0.9, GridUnitType.Star) : new GridLength(0);
        AdvancedToggle.Content = open ? "Close advanced  ‹" : "Advanced  ›";
        var area = SystemParameters.WorkArea;
        MinWidth = open ? Math.Min(940, area.Width) : 520;
        Width = open ? Math.Min(_compactWidth + 494, area.Width) : _compactWidth;
        if (WindowState == WindowState.Normal && area.Contains(new Point(_compactLeft, Top)))
            Left = open ? Math.Min(_compactLeft, area.Right - Width) : _compactLeft;
    }

    private void LogToggle_Click(object sender, RoutedEventArgs e)
    {
        bool open = LogPanel.Visibility != Visibility.Visible;
        if (open)
        {
            _compactHeight = Height;
            _compactTop = Top;
        }
        LogPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        LogToggle.Content = open ? "Hide log  ⌃" : "Show log  ⌄";
        var area = SystemParameters.WorkArea;
        MinHeight = open ? Math.Min(590, area.Height) : 450;
        Height = open ? Math.Min(_compactHeight + 226, area.Height) : _compactHeight;
        if (WindowState == WindowState.Normal && area.Contains(new Point(Left, _compactTop)))
            Top = open ? Math.Min(_compactTop, area.Bottom - Height) : _compactTop;
        if (open) ActivityLog.ScrollToEnd();
    }
}
