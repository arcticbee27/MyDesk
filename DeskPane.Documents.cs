using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MyDesk;

public partial class DeskPane
{
    private string? _documentPath;
    private DocumentTextPane? _documentTextPane;

    private void OpenDocument(string path, bool focus = true, int? page = null)
    {
        if (!File.Exists(path))
        {
            ShowError("打开文件失败", "找不到文件。请刷新目录后再试。");
            return;
        }

        CloseDocumentTextPane();
        _documentPath = path;
        DocumentName.Text = Path.GetFileName(path);
        DocumentName.ToolTip = DocumentName.Text;
        Host.SetPaneTitle($"MyDesk — {DocumentName.Text}");
        DocumentStatus.Text = "正在加载预览…";
        DocumentStatus.ToolTip = null;
        LibraryView.Visibility = Visibility.Collapsed;
        DocumentView.Visibility = Visibility.Visible;
        if (focus)
            FocusDocument();

        if (NoteFiles.IsPowerPoint(path) || page.HasValue)
        {
            OpenPagedPreview(path, page ?? 1);
            return;
        }

        _ = Host.DocumentText.WarmAsync(path);
        var preview = new DocumentPreview();
        AutomationProperties.SetName(preview, "文档预览");
        DocumentContent.Content = preview;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (DocumentContent.Content != preview)
            {
                return;
            }

            try
            {
                preview.Open(path);
                DocumentStatus.Text = "";
            }
            catch (Exception error) when (error is COMException or Win32Exception or InvalidCastException ||
                IsFileError(error))
            {
                ShowDocumentPreviewError(path, error);
            }
        }));
    }

    private void DocumentBack_Click(object sender, RoutedEventArgs e)
    {
        CloseDocumentTextPane();
        ReleaseDocumentPreview();
        _documentPath = null;
        DocumentView.Visibility = Visibility.Collapsed;
        ShowLibrary();
    }

    private void FocusDocument()
    {
        if (DocumentContent.Content is Image image && image.Focus())
            return;

        DocumentBackButton.Focus();
    }

    private void RefreshOpenDocument(IReadOnlyList<PathRelocation>? relocations)
    {
        if (_documentPath is not { } path)
            return;

        string relocated = PathRelocation.UpdatePath(relocations, path) ?? path;
        if (!File.Exists(relocated))
        {
            bool focus = DocumentView.IsKeyboardFocusWithin;
            CloseDocumentTextPane();
            ReleaseDocumentPreview();
            _documentPath = null;
            DocumentView.Visibility = Visibility.Collapsed;
            ShowLibrary(focus);
        }
        else if (!string.Equals(path, relocated, StringComparison.Ordinal))
        {
            bool focus = DocumentView.IsKeyboardFocusWithin;
            bool textFocused = _documentTextPane?.IsKeyboardFocusWithin == true;
            CloseDocumentTextPane();
            if (DocumentStatus.Text == "正在加载预览…")
            {
                int? page = _pageLoad is null ? null : _pageNumber;
                ReleaseDocumentPreview();
                OpenDocument(relocated, focus, page);
                return;
            }

            _documentPath = relocated;
            DocumentName.Text = Path.GetFileName(relocated);
            DocumentName.ToolTip = relocated;
            if (textFocused)
                FocusDocument();
        }
    }

    private void ReleaseDocumentPreview()
    {
        ReleasePagedPreview();
        if (DocumentContent.Content is DocumentPreview preview)
        {
            preview.Dispose();
        }

        DocumentContent.Content = null;
    }

    private void ShowDocumentPreviewError(string path, Exception error)
    {
        ReleaseDocumentPreview();
        DocumentStatus.Text = "无法预览此文件。请选择「用默认应用打开」。";
        DocumentStatus.ToolTip = error.Message;
        if (NoteFiles.IsPptx(path))
        {
            OpenInDefaultApp(path, fromPreview: true);
        }
    }

    private void OpenDocumentExternally_Click(object sender, RoutedEventArgs e)
    {
        if (_documentPath is { } path)
        {
            OpenInDefaultApp(path);
        }
    }

    private void ExtractDocumentText_Click(object sender, RoutedEventArgs e)
    {
        if (_documentTextPane is { } existing)
        {
            existing.FocusPageInput();
            return;
        }

        if (_documentPath is { } path)
        {
            var pane = new DocumentTextPane(Host.DocumentText, path, _pageNumber,
                () => ExtractDocumentTextButton.IsKeyboardFocused);
            pane.CloseRequested += (_, _) =>
            {
                CloseDocumentTextPane();
                ExtractDocumentTextButton.Focus();
            };
            _documentTextPane = pane;
            DocumentTextColumn.Width = new GridLength(0.65, GridUnitType.Star);
            DocumentTextHost.Content = pane;
        }
    }

    private void CloseDocumentTextPane()
    {
        if (_documentTextPane is not { } pane)
            return;

        _documentTextPane = null;
        pane.Close();
        DocumentTextHost.Content = null;
        DocumentTextColumn.Width = new GridLength(0);
    }

    private void OpenInDefaultApp(string path, bool fromPreview = false)
    {
        try
        {
            if (!File.Exists(path))
            {
                throw new FileNotFoundException("找不到文件。请返回目录并刷新。");
            }

            LaunchDocument(path);
            if (fromPreview)
            {
                DocumentStatus.Text = "已交给外部应用打开此文件。";
                DocumentStatus.ToolTip = null;
            }
        }
        catch (Exception error) when (error is Win32Exception || IsFileError(error))
        {
            string message = error is Win32Exception { NativeErrorCode: 1155 }
                ? "请为此文件类型设置 Windows 默认应用后重试。"
                : error.Message;
            if (fromPreview)
            {
                DocumentStatus.ToolTip = message;
            }
            else
            {
                ShowError("打开文件失败", message);
            }
        }
    }

    private static void LaunchDocument(string path)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "open" });
        }
        catch (Win32Exception error) when (NoteFiles.IsPptx(path) &&
            error.NativeErrorCode is 1155 or 1156 or 1722 or 1753)
        {
            // If the document association or its DDE/RPC handoff fails, use the registered Office executable.
            const string appPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\POWERPNT.EXE";
            using var perUser = Registry.CurrentUser.OpenSubKey(appPath);
            using var perMachine = Registry.LocalMachine.OpenSubKey(appPath);
            var powerPoint = new[] { perUser?.GetValue(null) as string, perMachine?.GetValue(null) as string }
                .FirstOrDefault(file => file is not null && Path.IsPathFullyQualified(file) &&
                    Path.GetFileName(file).Equals("POWERPNT.EXE", StringComparison.OrdinalIgnoreCase) && File.Exists(file));
            if (powerPoint is null)
            {
                throw;
            }

            var start = new ProcessStartInfo(powerPoint) { UseShellExecute = false };
            start.ArgumentList.Add(path);
            using var process = Process.Start(start);
        }
    }
}
