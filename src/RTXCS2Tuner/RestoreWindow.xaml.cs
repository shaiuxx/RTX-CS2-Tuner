using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace RTXCS2Tuner;

public partial class RestoreWindow : Window
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly IReadOnlyList<RestoreOptionPlan> _plans;
    internal RestoreOptionPlan SelectedPlan => _plans[UndoTab.IsChecked == true && _plans.Count > 1 ? 1 : 0];

    internal RestoreWindow(IReadOnlyList<RestoreOptionPlan> plans)
    {
        _plans = plans;
        InitializeComponent();

        OriginalTab.Content = plans[0].Title;
        if (plans.Count > 1)
        {
            UndoTab.Content = plans[1].Title;
            UndoTab.Visibility = Visibility.Visible;
        }

        RefreshSelectedPlan();
    }

    private void Window_SourceInitialized(object sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        int dark = 1;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
    }

    private void PlanTab_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _plans is null) return;
        RefreshSelectedPlan();
    }

    private void RefreshSelectedPlan()
    {
        var plan = SelectedPlan;
        PlanSubtitleText.Text = plan.Subtitle;
        DiffItemsList.ItemsSource = plan.DiffItems;
        EmptyDiffText.Visibility = plan.ChangeCount == 0 ? Visibility.Visible : Visibility.Collapsed;

        SummaryFooterText.Text = plan.ChangeCount == 0
            ? "No changes required"
            : $"{plan.Writes.Count} to restore  ·  {plan.Removals.Count} to clear";

        ConfirmButton.Content = plan.ChangeCount switch
        {
            0 => "No Changes",
            1 => "Restore 1 Setting",
            _ => $"Restore {plan.ChangeCount} Settings"
        };
        ConfirmButton.IsEnabled = plan.ChangeCount > 0;
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}
