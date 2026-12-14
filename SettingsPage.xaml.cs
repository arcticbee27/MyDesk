using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MyDesk;

public partial class SettingsPage : UserControl
{
    private static DeskTheme Theme => ((App)Application.Current).Theme;

    public SettingsPage() => InitializeComponent();

    internal void FocusSelectedMode()
    {
        SaveError.Visibility = Visibility.Collapsed;
        SyncSelection().Focus();
    }

    private RadioButton SyncSelection()
    {
        RadioButton card = Theme.Mode switch
        {
            AppearanceMode.Light => LightMode,
            AppearanceMode.Dark => DarkMode,
            _ => SystemMode
        };
        card.IsChecked = true;
        return card;
    }

    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        var card = (RadioButton)sender;
        bool saved = Theme.Select((AppearanceMode)card.Tag);
        SaveError.Visibility = saved ? Visibility.Collapsed : Visibility.Visible;
        if (!saved)
            SyncSelection();
    }

    private void Back_Click(object sender, RoutedEventArgs e) => ((MainWindow)Window.GetWindow(this)).CloseSettings();

    private void Settings_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Back_Click(sender, e);
            e.Handled = true;
        }
    }
}
