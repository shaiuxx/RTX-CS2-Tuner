using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace RTXCS2Tuner;

public partial class MainWindow : Window
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private StartupState? _state;
    private ProfileOverview? _overview;
    private bool _isBusy;
    private TuneOptions Options => new(KeepReflex.IsChecked == true, KeepGsync.IsChecked == true,
        _skipped.Count == 0 ? null : _skipped.Order().ToArray());

    public MainWindow()
    {
        InitializeComponent();
    }

    private void Window_SourceInitialized(object sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        int dark = 1;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        SetBusy(true, "Detecting GPU and verifying AppData backup...");
        try
        {
            StartupState state = await Task.Run(ProfileService.Initialize);
            _state = state;

            GpuNameText.Text = state.Gpu.DriverVersion > 0
                ? $"{state.Gpu.Name}  ·  Driver {state.Gpu.FormattedDriverVersion}"
                : state.Gpu.Name;
            AppendLog(GpuNameText.Text);
            SeriesBadgeText.Text = ProfileService.FormatSeriesLabel(state.Gpu.Series);

            bool unsupportedGpu = state.Gpu.Series == RtxSeries.Unsupported;
            if (unsupportedGpu)
            {
                SeriesBadge.Background = new SolidColorBrush(Color.FromRgb(42, 26, 26));
                SeriesBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(92, 46, 46));
                SeriesBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(235, 130, 130));
            }

            BackupPathText.Text = state.Backup?.Description ?? "Original backup unavailable";
            BackupPathText.ToolTip = state.Backup?.FilePath;
            if (state.Backup is not null)
            {
                AppendLog(state.Backup.Description);
                AppendLog(state.Backup.FilePath);
                if (state.Backup.Payload.DriverValuesUtc is { } date)
                    AppendLog($"Driver values captured separately · {date.LocalDateTime:g}");
            }

            SetStatus(state.StatusMessage, isError: unsupportedGpu || state.Backup is null);
            await RefreshOverview();
        }
        catch (Exception ex)
        {
            GpuNameText.Text = "Initialization Error";
            SeriesBadgeText.Text = "Error";
            BackupPathText.Text = "%AppData%\\RTXCS2Tuner";
            ProfileStateText.Text = "Profile unavailable";
            PreviewText.Text = "Unavailable";
            SetStatus(ex.Message, isError: true);
        }
        finally
        {
            _isBusy = false;
            RefreshButtons();
        }
    }

    private async Task RefreshOverview()
    {
        _overview = null;
        ProfileStateText.Text = "Profile unavailable";
        PreviewText.Text = "Unavailable";
        if (_state?.Backup is null || _state.Gpu.Series == RtxSeries.Unsupported) return;

        try
        {
            var overview = await Task.Run(ProfileService.ReadOverview);
            _overview = overview;
            ProfileStateText.Text = overview.Status;
            ProfileStateText.Foreground = overview.Warning is not null || overview.FromApplied > 0
                ? new SolidColorBrush(Color.FromRgb(244, 191, 104))
                : overview.FromApplied == 0
                    ? new SolidColorBrush(Color.FromRgb(158, 224, 34))
                    : (Brush)FindResource("TextSecondaryBrush");
            AppendLog($"Original → current · Differences: {overview.FromOriginal}");
            if (overview.Applied is { } applied)
            {
                AppendLog($"Last applied · {applied.CreatedUtc.LocalDateTime:g} · {overview.AppliedChanges} changes from original");
                if (applied.Options is { } options)
                    AppendLog($"Last tune · Keep Reflex config: {options.KeepReflex} · Keep Gsync: {options.KeepGsync}");
            }
            AppendLog(overview.Status);
            LoadChoices(_state.Gpu.Series, overview.DriverValues);
            UpdatePreview();
            AppendLog($"Tune CS2 · {PreviewText.Text}");
        }
        catch (Exception ex)
        {
            ProfileStateText.Text = "Unable to read the current profile.";
            AppendLog(ex.Message);
        }
    }

    private void KeepOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_overview is null) return;
        UpdatePreview();
        var option = (System.Windows.Controls.CheckBox)sender;
        AppendLog($"{option.Content} {(option.IsChecked == true ? "on" : "off")} · {PreviewText.Text}");
    }

    private void UpdatePreview()
    {
        if (_overview is null || _state is null) return;
        var options = Options;
        var plan = TuningPlan.Create(_state.Gpu.Series, options, _overview.Current);
        UpdateChoices(options);
        PreviewText.Text = plan.Count == 1 ? "1 pending change" : $"{plan.Count} pending changes";
        PreviewText.ToolTip = $"{plan.Writes.Count} to set · {plan.Removals.Count} to remove";
    }

    private async void TuneButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _state?.Backup is null || _state.Gpu.Series == RtxSeries.Unsupported)
        {
            return;
        }

        RtxSeries series = _state.Gpu.Series;
        string seriesLabel = ProfileService.FormatSeriesLabel(series);
        var options = Options;
        await RunOperation($"Tune CS2 · {seriesLabel}", log => ProfileService.TuneCounterStrike2(series, options, log));
    }

    private async void RestoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _state?.Backup is null)
        {
            return;
        }

        SetBusy(true, "Reading saved settings for review...");
        try
        {
            var choices = await Task.Run(ProfileService.ReviewRestore);
            var review = new RestoreWindow(choices) { Owner = this };
            if (review.ShowDialog() != true)
            {
                SetStatus("Restore closed. No driver changes.", isError: false);
                return;
            }
            var selected = review.Selected;
            await RunOperation("Restoring saved values", log => ProfileService.Restore(selected, log));
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
        }
        finally
        {
            _isBusy = false;
            RefreshButtons();
        }
    }

    private async void CompareButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _state?.Backup is null) return;
        await RunOperation("Compare backup · read only", ProfileService.CompareBackup);
    }

    private async Task RunOperation(string title, Func<IProgress<string>, ProfileResult> operation)
    {
        ActivityLog.AppendText(Environment.NewLine);
        SetBusy(true, title);
        var log = new Progress<string>(AppendLog);
        try
        {
            var result = await Task.Run(() => operation(log));
            SetStatus(result.Summary, isError: !result.Verified, isSuccess: result.Verified);
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
        }
        finally
        {
            await RefreshOverview();
            _isBusy = false;
            RefreshButtons();
        }
    }

    private void AppendLog(string message)
    {
        ActivityLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        ActivityLog.ScrollToEnd();
        CopyButton.IsEnabled = true;
        CopyButton.Content = "Copy log";
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(ActivityLog.Text);
            CopyButton.Content = "Copied";
        }
        catch (ExternalException)
        {
            CopyButton.Content = "Try again";
        }
    }

    private void SetBusy(bool busy, string message)
    {
        _isBusy = busy;
        TuneButton.IsEnabled = false;
        RestoreButton.IsEnabled = false;
        CompareButton.IsEnabled = false;
        KeepReflex.IsEnabled = KeepGsync.IsEnabled = false;
        AdvancedPanel.IsEnabled = false;
        SetStatus(message, isError: false);
    }

    private void RefreshButtons()
    {
        bool ready = !_isBusy && _state?.Backup is not null;
        TuneButton.IsEnabled = ready && _overview is not null && _state?.Gpu.Series != RtxSeries.Unsupported;
        KeepReflex.IsEnabled = KeepGsync.IsEnabled = TuneButton.IsEnabled;
        AdvancedPanel.IsEnabled = TuneButton.IsEnabled;
        AdvancedToggle.IsEnabled = TuneButton.IsEnabled || AdvancedPanel.IsVisible;
        RestoreButton.IsEnabled = ready;
        CompareButton.IsEnabled = ready;
    }

    private void SetStatus(string message, bool isError, bool isSuccess = false)
    {
        AppendLog(isError ? $"Attention · {message}" : message);
        StatusText.Text = message;
        if (isError)
        {
            StatusText.Foreground = new SolidColorBrush(Color.FromRgb(240, 125, 125));
        }
        else if (isSuccess)
        {
            StatusText.Foreground = new SolidColorBrush(Color.FromRgb(158, 224, 34));
        }
        else
        {
            StatusText.Foreground = (Brush)FindResource("TextSecondaryBrush");
        }
    }
}
