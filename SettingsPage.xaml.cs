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
        SyncDefaultEditModeSelection();
        SyncSelection().Focus();
    }

    private void SyncDefaultEditModeSelection()
    {
        var defaultMode = (Window.GetWindow(this) as MainWindow)?.DocumentStates.DefaultEditMode
            ?? MarkdownEditMode.SplitPreview;
        RadioButton modeCard = defaultMode switch
        {
            MarkdownEditMode.InstantRender => DefaultModeInstant,
            MarkdownEditMode.Source => DefaultModeSource,
            _ => DefaultModeSplit
        };
        modeCard.IsChecked = true;
    }

    private void DefaultEditMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: MarkdownEditMode mode } &&
            Window.GetWindow(this) is MainWindow host)
        {
            host.DocumentStates.DefaultEditMode = mode;
        }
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
