using System.Windows;

namespace RTXCS2Tuner;

public partial class RestoreWindow : Window
{
    private readonly IReadOnlyList<RestorePlan> _choices;
    internal RestorePlan Selected => _choices[Undo.IsChecked == true ? 1 : 0];

    internal RestoreWindow(IReadOnlyList<RestorePlan> choices)
    {
        _choices = choices;
        InitializeComponent();
        Original.Content = choices[0].Title;
        if (choices.Count > 1) Undo.Content = choices[1].Title;
        else Undo.Visibility = Visibility.Collapsed;
        Original.IsChecked = true;
    }

    private void Source_Changed(object sender, RoutedEventArgs e)
    {
        var choice = Selected;
        Explanation.Text = (choice == _choices[0]
            ? "Checks the settings covered by the tuner. "
            : "Undoes only settings changed by the last tune. ") +
            "Inherited settings revert to the driver. If an inherited value changed, its saved value is set for CS2 only.";
        int count = choice.Changes.Count;
        Preview.Text = choice.Preview();
        Preview.ScrollToHome();
        Confirm.Content = count switch
        {
            0 => "No changes needed",
            1 => "Restore 1 setting",
            _ => $"Restore {count} settings"
        };
        Confirm.IsEnabled = count > 0;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
