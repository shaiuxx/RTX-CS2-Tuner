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
            SeriesBadgeText.Text = ProfileService.FormatSeriesLabel(state.Gpu.Series);

            bool driverSupported = NvApiInterop.IsDriverVersionSupported(state.Gpu.DriverVersion);
            if (state.Gpu.Series == RtxSeries.Unsupported || !driverSupported)
            {
                SeriesBadge.Background = new SolidColorBrush(Color.FromRgb(42, 26, 26));
                SeriesBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(92, 46, 46));
                SeriesBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(235, 130, 130));
                if (state.Gpu.Series != RtxSeries.Unsupported && !driverSupported)
                {
                    SeriesBadgeText.Text = "Driver Update Required";
                }
            }

            BackupPathText.Text = state.BackupReady
                ? $"Backup saved: %AppData%\\RTXCS2Tuner\\initial_cs2_backup.json"
                : "Backup unavailable";

            SetStatus(state.StatusMessage, isError: state.Gpu.Series == RtxSeries.Unsupported || !driverSupported);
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
        SetBusy(true, $"Applying Counter-Strike 2 profile for {seriesLabel}...");

        try
        {
            await Task.Run(() => ProfileService.TuneCounterStrike2(series));
            SetStatus($"Counter-Strike 2 profile tuned for {seriesLabel}.", isError: false, isSuccess: true);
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

    private async void RestoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _state is null || !_state.BackupReady)
        {
            return;
        }

        SetBusy(true, "Restoring initial Counter-Strike 2 settings from AppData backup...");

        try
        {
            await Task.Run(() => ProfileService.RestoreInitialDefaults());
            SetStatus("Original Counter-Strike 2 settings restored from AppData backup.", isError: false, isSuccess: true);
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

    private void SetBusy(bool busy, string message)
    {
        _isBusy = busy;
        TuneButton.IsEnabled = false;
        RestoreButton.IsEnabled = false;
        SetStatus(message, isError: false);
    }

    private void RefreshButtons()
    {
        bool canTune = !_isBusy
            && _state is not null
            && _state.Gpu.Series != RtxSeries.Unsupported
            && NvApiInterop.IsDriverVersionSupported(_state.Gpu.DriverVersion);
        bool canRestore = !_isBusy && _state is not null && _state.BackupReady;
        TuneButton.IsEnabled = canTune;
        RestoreButton.IsEnabled = canRestore;
    }

    private void SetStatus(string message, bool isError, bool isSuccess = false)
    {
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
