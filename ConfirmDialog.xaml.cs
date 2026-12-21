using System.Windows;

namespace MyDesk;

public partial class ConfirmDialog : Window
{
    internal ConfirmDialog(
        Window owner,
        string title,
        string message,
        string confirmText = "确定",
        string cancelText = "取消",
        bool isDanger = false)
    {
        InitializeComponent();
        Owner = owner;
        Title = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
        CancelButton.Content = cancelText;
        if (isDanger && TryFindResource("DangerButton") is Style dangerStyle)
        {
            ConfirmButton.Style = dangerStyle;
        }
    }

    internal static bool Show(
        Window owner,
        string title,
        string message,
        string confirmText = "确定",
        string cancelText = "取消",
        bool isDanger = false)
    {
        var dialog = new ConfirmDialog(owner, title, message, confirmText, cancelText, isDanger);
        return dialog.ShowDialog() == true;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
