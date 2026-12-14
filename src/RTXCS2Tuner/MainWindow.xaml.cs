using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace RTXCS2Tuner;

public partial class MainWindow : Window
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private StartupState? _state;
    private bool _isBusy;
    private bool _isCheckingUpdates;
    private bool _initializingPrefs;
    private string? _availableUpdateUrl;
    private List<SettingGroupViewModel> _groups = [];
    private List<SettingItemViewModel> _allItems = [];
    private SettingGroupViewModel? _activeDetailGroup;
    private ReferenceWindow? _refWindow;

    public MainWindow()
    {
        InitializeComponent();
        AppVersionText.Text = $"v{UpdateService.GetCurrentVersionString()}";
        _initializingPrefs = true;
        AutoUpdateSwitch.IsChecked = UpdateService.LoadAutoCheckUpdates();
        _initializingPrefs = false;
    }

    private void Window_SourceInitialized(object sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        int dark = 1;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        if (_refWindow is not null && _refWindow.IsLoaded)
        {
            _refWindow.Close();
        }
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        SetBusy(true, "Detecting GPU and verifying AppData backup...");
        try
        {
            StartupState state = await Task.Run(ProfileService.Initialize);
            _state = state;

            _groups = ReferenceCatalog.BuildGroupsForSeries(state.Gpu.Series, state.Gpu.MemoryBusBits, state.Gpu.DriverVersion, OnSelectionChanged);
            _allItems = _groups.SelectMany(g => g.Items).ToList();
            ModulesItemsControl.ItemsSource = _groups;

            string seriesLabel = ProfileService.FormatSeriesLabel(state.Gpu.Series);
            string busPart = state.Gpu.MemoryBusBits > 0 ? $"  ·  {state.Gpu.MemoryBusBits}-bit" : "";
            string vramPart = state.Gpu.VramMegabytes > 0 ? $"  ·  {Math.Round(state.Gpu.VramMegabytes / 1024.0):0} GB" : "";
            string drvNote = state.Gpu.DriverVersion > 0 && !NvApiInterop.IsDriverVersionRecommended(state.Gpu.DriverVersion)
                ? $"  ·  Driver {state.Gpu.FormattedDriverVersion} (621.40+ recommended)"
                : $"  ·  Driver {state.Gpu.FormattedDriverVersion}";
            HardwareSummaryText.Text = $"{state.Gpu.Name}  ·  {seriesLabel}{busPart}{vramPart}{drvNote}";

            uint autoRing = ProfileCatalog.ComputeUploadRingLimitBytes(state.Gpu.MemoryBusBits);
            AppendLog($"Detected {state.Gpu.Name} ({seriesLabel}, {state.Gpu.MemoryBusBits}-bit bus, Driver {state.Gpu.FormattedDriverVersion})");
            AppendLog($"Auto upload ring ceiling (0x00DB3858): 0x{autoRing:X8} ({autoRing / 1024} KB)");
            int belowMinCount = _allItems.Count(x => x.IsDriverBelowMin);
            if (belowMinCount > 0)
            {
                AppendLog($"Driver {state.Gpu.FormattedDriverVersion}: {belowMinCount} settings require newer Driver 621+ (621.40 recommended) and are marked in each module.");
            }
            AppendLog(state.StatusMessage);

            _isBusy = false;
            OnSelectionChanged();

            if (AutoUpdateSwitch.IsChecked == true)
            {
                _ = RunUpdateCheckAsync(isManual: false);
            }
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message);
        }
        finally
        {
            _isBusy = false;
            RefreshButtons();
        }
    }

    private void OnSelectionChanged()
    {
        if (_allItems.Count == 0) return;

        int total = _allItems.Count;
        int enabled = _allItems.Count(x => x.IsEnabled);
        int customCount = _allItems.Count(x => x.IsCustom);

        ActiveSummaryPill.Text = customCount > 0
            ? $"{enabled} of {total} active  ·  {customCount} custom"
            : $"{enabled} of {total} active";
        MasterSelectAllBox.IsChecked = enabled == 0 ? false : enabled == total ? true : null;

        if (_activeDetailGroup is not null)
        {
            DetailModuleSubText.Text = $"{_activeDetailGroup.EnabledCount} of {_activeDetailGroup.TotalCount} settings active  ·  Pick an option or double-click hex to edit";
        }

        if (!_isBusy && _state is not null)
        {
            string backupNote = _state.BackupReady ? "Backup ready" : "Backup unavailable";
            string customNote = customCount > 0 ? $"  ·  {customCount} custom" : "";
            SetStatus($"Ready  ·  {enabled} settings selected{customNote}  ·  {backupNote}");
        }

        RefreshButtons();
    }

    private void AdvancedMode_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        bool unlocked = AdvancedModeSwitch.IsChecked == true;
        if (!unlocked && ModuleDetailView.Visibility == Visibility.Visible)
        {
            CommitAllActiveEdits();
            BackToModules_Click(this, new RoutedEventArgs());
        }
    }

    private void MasterSelectAll_Click(object sender, RoutedEventArgs e)
    {
        int total = _allItems.Count;
        int enabled = _allItems.Count(x => x.IsEnabled);
        bool target = enabled < total;

        foreach (var g in _groups)
        {
            foreach (var item in g.Items) item.SetSilently(target);
            g.NotifyStateChanged();
        }

        OnSelectionChanged();
    }

    private void CustomizeGroup_Click(object sender, RoutedEventArgs e)
    {
        if (AdvancedModeSwitch.IsChecked != true) return;
        if (sender is Button { Tag: string groupTitle })
        {
            OpenModuleDetail(groupTitle);
        }
    }

    public void OpenModuleDetail(string groupTitle)
    {
        var grp = _groups.FirstOrDefault(g => g.Title == groupTitle);
        if (grp is null) return;

        _activeDetailGroup = grp;
        DetailModuleTitleText.Text = $"{grp.IndexCode}  {grp.ShortTitle}";
        DetailModuleSubText.Text = $"{grp.EnabledCount} of {grp.TotalCount} settings active  ·  Pick an option or double-click hex to edit";
        DetailSearchBox.Text = "";
        RefreshDetailList();

        ModulesGridView.Visibility = Visibility.Collapsed;
        ActivityLogView.Visibility = Visibility.Collapsed;
        ModuleDetailView.Visibility = Visibility.Visible;
    }

    private void OpenLogView()
    {
        CommitAllActiveEdits();
        _activeDetailGroup = null;
        ModulesGridView.Visibility = Visibility.Collapsed;
        ModuleDetailView.Visibility = Visibility.Collapsed;
        ActivityLogView.Visibility = Visibility.Visible;
    }

    private void ToggleLogView_Click(object sender, RoutedEventArgs e)
    {
        if (ActivityLogView.Visibility == Visibility.Visible)
        {
            BackToModules_Click(sender, e);
        }
        else
        {
            OpenLogView();
        }
    }

    private void BackToModules_Click(object sender, RoutedEventArgs e)
    {
        CommitAllActiveEdits();
        _activeDetailGroup = null;
        ModuleDetailView.Visibility = Visibility.Collapsed;
        ActivityLogView.Visibility = Visibility.Collapsed;
        ModulesGridView.Visibility = Visibility.Visible;
    }

    private async void CompareBackup_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        AppendLog("Comparing live Counter-Strike 2 profile against initial backup...");
        try
        {
            var lines = await Task.Run(ProfileService.CompareLiveAgainstInitialBackup);
            foreach (string line in lines) AppendLog("  " + line);
        }
        catch (Exception ex)
        {
            AppendLog($"Compare failed: {ex.Message}");
        }
    }

    private void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(ActivityLogBox.Text);
            CopyLogButton.Content = "Copied";
        }
        catch
        {
        }
    }

    private void AppendLog(string message)
    {
        string entry = $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}";
        if (Dispatcher.CheckAccess())
        {
            ActivityLogBox.AppendText(entry);
            ActivityLogBox.ScrollToEnd();
            CopyLogButton.Content = "Copy Log";
        }
        else
        {
            Dispatcher.BeginInvoke(() =>
            {
                ActivityLogBox.AppendText(entry);
                ActivityLogBox.ScrollToEnd();
                CopyLogButton.Content = "Copy Log";
            });
        }
    }

    private void CommitAllActiveEdits()
    {
        foreach (var item in _allItems)
        {
            if (item.IsEditing) item.CommitEdit();
            if (item.IsDropdownOpen) item.IsDropdownOpen = false;
        }
    }

    private void OptionsDropdownButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SettingItemViewModel item })
        {
            bool next = !item.IsDropdownOpen;
            CommitAllActiveEdits();
            item.IsDropdownOpen = next;
        }
    }

    private void PresetOptionItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: PresetHexOption option })
        {
            option.Owner.ApplyRawValue(option.RawValue);
        }
    }

    private void DropdownCustomHex_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SettingItemViewModel item })
        {
            item.BeginEdit();
        }
    }

    private void HexValue_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2) return;
        if (sender is FrameworkElement { DataContext: SettingItemViewModel item })
        {
            CommitAllActiveEdits();
            item.BeginEdit();
            e.Handled = true;
        }
    }

    private void HexEditor_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox tb && tb.IsVisible)
        {
            Dispatcher.BeginInvoke(() =>
            {
                tb.Focus();
                tb.SelectAll();
            });
        }
    }

    private void HexEditor_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        foreach (char c in e.Text)
        {
            bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!isHex)
            {
                e.Handled = true;
                return;
            }
        }
    }

    private void HexEditor_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: SettingItemViewModel item }) return;
        if (e.Key == Key.Enter)
        {
            item.CommitEdit();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            item.CancelEdit();
            e.Handled = true;
        }
    }

    private void HexEditor_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: SettingItemViewModel item } && item.IsEditing)
        {
            item.CommitEdit();
        }
    }

    private void ResetHex_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SettingItemViewModel item })
        {
            item.ResetToPreset();
        }
    }

    private void DetailSearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshDetailList();

    private void RefreshDetailList()
    {
        if (_activeDetailGroup is null) return;
        IEnumerable<SettingItemViewModel> q = _activeDetailGroup.Items;
        string s = DetailSearchBox.Text.Trim();
        if (s.Length > 0)
        {
            q = q.Where(x =>
                x.Name.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                x.IdHex.Contains(s, StringComparison.OrdinalIgnoreCase));
        }
        DetailSettingsList.ItemsSource = q.ToList();
    }

    private void AutoUpdateSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _initializingPrefs) return;
        bool enabled = AutoUpdateSwitch.IsChecked == true;
        UpdateService.SaveAutoCheckUpdates(enabled);
        AppendLog(enabled
            ? "Auto update checks enabled (GitHub Releases)."
            : "Auto update checks disabled.");
    }

    private async void UpdateCheck_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_availableUpdateUrl))
        {
            UpdateService.OpenReleasePage(_availableUpdateUrl);
            AppendLog($"Opened GitHub release page: {_availableUpdateUrl}");
            return;
        }

        await RunUpdateCheckAsync(isManual: true);
    }

    private async Task RunUpdateCheckAsync(bool isManual)
    {
        if (_isCheckingUpdates) return;
        _isCheckingUpdates = true;
        UpdateCheckButton.IsEnabled = false;
        UpdateCheckButton.Content = "Checking...";
        if (isManual)
        {
            SetStatus("Checking GitHub Releases for updates...");
        }

        try
        {
            UpdateCheckResult result = await UpdateService.CheckForUpdatesAsync();
            AppendLog($"Update check: {result.Message}");

            if (result.Success && result.UpdateAvailable)
            {
                _availableUpdateUrl = result.ReleaseUrl;
                UpdateCheckButton.Content = $"Update v{result.LatestVersion}  ↗";
                UpdateCheckButton.Style = (Style)FindResource("VillaPrimaryButton");
                UpdateCheckButton.ToolTip = $"Open GitHub release v{result.LatestVersion}";
                SetStatus($"Update available  ·  v{result.LatestVersion} on GitHub (current v{result.CurrentVersion})");
            }
            else if (result.Success)
            {
                _availableUpdateUrl = null;
                if (isManual)
                {
                    SetStatus($"Up to date  ·  v{result.CurrentVersion} (latest on GitHub: v{result.LatestVersion})");
                    UpdateCheckButton.Content = "Up to date";
                    UpdateCheckButton.IsEnabled = true;
                    await Task.Delay(2400);
                    if (_availableUpdateUrl is null && !_isCheckingUpdates)
                    {
                        UpdateCheckButton.Content = "Check for Updates";
                    }
                }
                else
                {
                    UpdateCheckButton.Content = "Check for Updates";
                }
            }
            else
            {
                UpdateCheckButton.Content = "Check for Updates";
                if (isManual)
                {
                    SetStatus(result.Message);
                }
            }
        }
        finally
        {
            _isCheckingUpdates = false;
            UpdateCheckButton.IsEnabled = true;
            if (_availableUpdateUrl is null && UpdateCheckButton.Content is string s && s == "Checking...")
            {
                UpdateCheckButton.Content = "Check for Updates";
            }
        }
    }

    private void OpenReference_Click(object sender, RoutedEventArgs e)
    {
        if (_refWindow is null || !_refWindow.IsLoaded)
        {
            _refWindow = new ReferenceWindow(_activeDetailGroup?.Title, false, _state?.Gpu.MemoryBusBits ?? 0, _state?.Gpu.DriverVersion ?? 0);
            _refWindow.Show();
        }
        else
        {
            _refWindow.Activate();
        }
    }

    private async void TuneButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _state is null || _state.Gpu.Series == RtxSeries.Unsupported) return;

        CommitAllActiveEdits();

        var enabledIds = _allItems.Where(x => x.IsEnabled).Select(x => x.Id).ToHashSet();
        if (enabledIds.Count == 0)
        {
            SetStatus("Select at least one optimization module before tuning.");
            return;
        }

        var customDwords = _allItems
            .Where(x => x.IsEnabled && x.IsCustom && !x.IsQword)
            .ToDictionary(x => x.Id, x => (uint)x.RawValue);
        var customQwords = _allItems
            .Where(x => x.IsEnabled && x.IsCustom && x.IsQword)
            .ToDictionary(x => x.Id, x => x.RawValue);

        RtxSeries series = _state.Gpu.Series;
        string label = ProfileService.FormatSeriesLabel(series);
        SetBusy(true, $"Applying {enabledIds.Count} settings for {label}...");
        AppendLog($"Tune CS2 started ({enabledIds.Count} selected settings for {label})...");

        try
        {
            var report = await Task.Run(() => ProfileService.TuneCounterStrike2(series, enabledIds, customDwords, customQwords, AppendLog));
            foreach (string line in report.Lines) AppendLog("  " + line);
            AppendLog(report.Summary);
            SetStatus(report.Summary);
        }
        catch (Exception ex)
        {
            AppendLog($"Tune failed: {ex.Message}");
            SetStatus(ex.Message);
        }
        finally
        {
            _isBusy = false;
            RefreshButtons();
        }
    }

    private async void RestoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _state is null || !_state.BackupReady) return;

        SetBusy(true, "Preparing non-destructive restore preview...");
        try
        {
            var plans = await Task.Run(ProfileService.BuildRestorePlans);
            if (plans.Count == 0)
            {
                SetStatus("No valid backup file found in AppData.");
                return;
            }

            var dialog = new RestoreWindow(plans) { Owner = this };
            if (dialog.ShowDialog() != true)
            {
                SetStatus("Restore cancelled.");
                return;
            }

            var chosen = dialog.SelectedPlan;
            SetStatus($"Restoring {chosen.ChangeCount} managed settings...");
            AppendLog($"Restore started ({chosen.Title}, {chosen.ChangeCount} managed changes)...");
            var report = await Task.Run(() => ProfileService.ExecuteRestorePlan(chosen, AppendLog));
            foreach (string line in report.Lines) AppendLog("  " + line);
            AppendLog(report.Summary);
            SetStatus(report.Summary);
        }
        catch (Exception ex)
        {
            AppendLog($"Restore failed: {ex.Message}");
            SetStatus(ex.Message);
        }
        finally
        {
            _isBusy = false;
            RefreshButtons();
        }
    }

    private void SetBusy(bool busy, string message)
    {
        _isBusy = busy;
        TuneButton.IsEnabled = false;
        RestoreButton.IsEnabled = false;
        SetStatus(message);
    }

    private void SetStatus(string message)
    {
        StatusText.Text = message;
    }

    private void RefreshButtons()
    {
        bool canTune = !_isBusy
            && _state is not null
            && _state.Gpu.Series != RtxSeries.Unsupported
            && NvApiInterop.IsDriverVersionSupported(_state.Gpu.DriverVersion)
            && _allItems.Any(x => x.IsEnabled);
        bool canRestore = !_isBusy && _state is not null && _state.BackupReady;
        TuneButton.IsEnabled = canTune;
        RestoreButton.IsEnabled = canRestore;
    }
}
