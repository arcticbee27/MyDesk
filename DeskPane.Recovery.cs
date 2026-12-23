using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace MyDesk;

public partial class DeskPane
{
    internal void RefreshRecentView()
    {
        if (IsRecoveryView && LibraryView.Visibility == Visibility.Visible)
            RefreshLibrary();
    }

    private bool IsRecoveryView => _library.IsRecentPath(_browseFolder);

    private void ImportLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (_browseFolder is not { } destination || IsRecoveryView)
            return;

        var dialog = new OpenFileDialog
        {
            Title = "导入文件",
            Filter = NoteFiles.ImportFilter,
            Multiselect = true
        };

        if (dialog.ShowDialog(Host) != true)
            return;

        LibraryImportNotice.Visibility = Visibility.Collapsed;
        string[] documents;
        try
        {
            documents = _library.ImportPages(dialog.FileNames, destination).Where(NoteFiles.IsDocument).ToArray();
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowError("导入失败", error.Message);
            return;
        }

        var host = Host;
        host.NotifyLibraryChanged();
        if (documents.Length > 0)
        {
            host.DocumentText.EnqueueBackgroundWarm(documents);
        }
    }

    private void OpenRecoveryEntry(LibraryEntry entry)
    {
        string itemType = entry.IsPage ? "文件" : "文件夹";
        if (ConfirmDialog.Show(Host, $"恢复{itemType}", $"是否恢复该{itemType}？",
                confirmText: "恢复", tone: ConfirmDialogTone.Question))
        {
            RestoreLibraryEntries([entry]);
        }
    }

    private void RestoreRecent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LibraryEntry { IsRecovered: true } entry })
        {
            RestoreLibraryEntries([entry]);
        }
    }

    private void PurgeRecent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LibraryEntry { IsRecovered: true } entry })
        {
            PurgeLibraryEntries([entry]);
        }
    }

    private void BatchRestore_Click(object sender, RoutedEventArgs e) =>
        RestoreLibraryEntries(SelectedLibraryEntries(), finishBatch: true);

    private void RestoreLibraryEntries(IReadOnlyList<LibraryEntry> entries, bool finishBatch = false)
    {
        if (entries.Count == 0)
            return;

        try
        {
            _library.RestoreRecent(entries);
            FinishLibraryOperation(finishBatch);
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowError("恢复失败", error.Message);
        }
    }

    private void PurgeLibraryEntries(IReadOnlyList<LibraryEntry> entries, bool finishBatch = false)
    {
        if (entries.Count == 0)
            return;

        string selection = entries.Count == 1 ? $"「{entries[0].Name}」" : $"选中的 {entries.Count} 个项目";
        if (!ConfirmDialog.Show(Host, "彻底删除", $"彻底删除{selection}？此操作不可恢复。",
                confirmText: "彻底删除", isDanger: true))
        {
            return;
        }

        try
        {
            _library.DeleteRecentPermanently(entries);
            FinishLibraryOperation(finishBatch);
        }
        catch (Exception error) when (IsFileError(error))
        {
            Host.NotifyLibraryChanged();
            ShowError("彻底删除失败", error.Message);
        }
    }
}
