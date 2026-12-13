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
    private bool _isBusy;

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

            BackupPathText.Text = state.BackupReady
                ? "Backup: %AppData%\\RTXCS2Tuner\\initial_cs2_backup.json"
                : "Backup unavailable";

            SetStatus(state.StatusMessage, isError: unsupportedGpu);
        }
        catch (Exception ex)
        {
            GpuNameText.Text = "Initialization Error";
            SeriesBadgeText.Text = "Error";
            BackupPathText.Text = "%AppData%\\RTXCS2Tuner";
            SetStatus(ex.Message, isError: true);
        }
        finally
        {
            _isBusy = false;
            RefreshButtons();
        }
    }

    private async void TuneButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _state is null || _state.Gpu.Series == RtxSeries.Unsupported)
        {
            return;
        }

        RtxSeries series = _state.Gpu.Series;
        string seriesLabel = ProfileService.FormatSeriesLabel(series);
        await RunOperation($"Tune CS2 · {seriesLabel}", log => ProfileService.TuneCounterStrike2(series, log));
    }

    private async void RestoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _state is null || !_state.BackupReady)
        {
            return;
        }

        await RunOperation("Restore My Defaults", log => ProfileService.RestoreInitialDefaults(log));
    }

    private async void CompareButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _state is null || !_state.BackupReady) return;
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
        SetStatus(message, isError: false);
    }

    private void RefreshButtons()
    {
        bool canTune = !_isBusy
            && _state is not null
            && _state.Gpu.Series != RtxSeries.Unsupported;
        bool canRestore = !_isBusy && _state is not null && _state.BackupReady;
        TuneButton.IsEnabled = canTune;
        RestoreButton.IsEnabled = canRestore;
        CompareButton.IsEnabled = canRestore && _state?.Gpu.IsNvidiaAvailable == true;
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
