using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MyDesk;

internal enum ConfirmDialogResult
{
    Primary,
    Secondary,
    Cancel
}

internal enum ConfirmDialogTone
{
    None,
    Info,
    Question,
    Error
}

public partial class ConfirmDialog : Window
{
    internal ConfirmDialogResult Result { get; private set; } = ConfirmDialogResult.Cancel;

    internal ConfirmDialog(
        Window? owner,
        string title,
        string message,
        string confirmText = "确定",
        string? cancelText = "取消",
        string? secondaryText = null,
        bool isDanger = false,
        ConfirmDialogTone tone = ConfirmDialogTone.None)
    {
        InitializeComponent();
        if (owner is not null && owner.IsLoaded)
        {
            Owner = owner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        Title = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;

        if (string.IsNullOrEmpty(cancelText))
        {
            CancelButton.Visibility = Visibility.Collapsed;
            ConfirmButton.IsCancel = true;
        }
        else
        {
            CancelButton.Content = cancelText;
        }

        if (!string.IsNullOrEmpty(secondaryText))
        {
            SecondaryButton.Content = secondaryText;
            SecondaryButton.Visibility = Visibility.Visible;
        }

        if (isDanger && TryFindResource("DangerButton") is Style dangerStyle)
        {
            ConfirmButton.Style = dangerStyle;
        }

        ApplyTone(tone);
    }

    private void ApplyTone(ConfirmDialogTone tone)
    {
        if (tone == ConfirmDialogTone.None)
        {
            return;
        }

        BadgeBorder.Visibility = Visibility.Visible;
        switch (tone)
        {
            case ConfirmDialogTone.Error:
                BadgeGlyph.Text = "\uEA39";
                BadgeBorder.SetResourceReference(Border.BackgroundProperty, "DangerFill");
                BadgeGlyph.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
                break;
            case ConfirmDialogTone.Question:
                BadgeGlyph.Text = "\uE9CE";
                BadgeBorder.SetResourceReference(Border.BackgroundProperty, "ControlSelected");
                BadgeGlyph.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                break;
            case ConfirmDialogTone.Info:
                BadgeGlyph.Text = "\uE946";
                BadgeBorder.SetResourceReference(Border.BackgroundProperty, "ControlSelected");
                BadgeGlyph.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                break;
        }
    }

    internal static bool Show(
        Window? owner,
        string title,
        string message,
        string confirmText = "确定",
        string cancelText = "取消",
        bool isDanger = false,
        ConfirmDialogTone tone = ConfirmDialogTone.None)
    {
        var dialog = new ConfirmDialog(owner, title, message, confirmText, cancelText, secondaryText: null, isDanger, tone);
        return dialog.ShowDialog() == true && dialog.Result == ConfirmDialogResult.Primary;
    }

    internal static void ShowNotice(
        Window? owner,
        string title,
        string message,
        bool isError = false,
        string confirmText = "确定")
    {
        var dialog = new ConfirmDialog(
            owner,
            title,
            message,
            confirmText: confirmText,
            cancelText: null,
            secondaryText: null,
            isDanger: false,
            tone: isError ? ConfirmDialogTone.Error : ConfirmDialogTone.Info);
        dialog.ShowDialog();
    }

    internal static ConfirmDialogResult ShowThreeWay(
        Window? owner,
        string title,
        string message,
        string primaryText,
        string secondaryText,
        string cancelText = "取消",
        bool primaryIsDanger = false,
        ConfirmDialogTone tone = ConfirmDialogTone.Question)
    {
        var dialog = new ConfirmDialog(owner, title, message, primaryText, cancelText, secondaryText, primaryIsDanger, tone);
        dialog.ShowDialog();
        return dialog.Result;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        Result = ConfirmDialogResult.Primary;
        DialogResult = true;
    }

    private void Secondary_Click(object sender, RoutedEventArgs e)
    {
        Result = ConfirmDialogResult.Secondary;
        DialogResult = true;
    }
}
