using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace MyDesk;

public partial class DeskPane
{
    private bool _importing;

    internal void RefreshRecentView()
    {
        if (IsRecoveryView && LibraryView.Visibility == Visibility.Visible)
            RefreshLibrary();
    }

    private bool IsRecoveryView => _library.IsRecentPath(_browseFolder);

    private async void ImportLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (_browseFolder is not { } destination || IsRecoveryView || _importing)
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
        _importing = true;
        LibraryImportButton.IsEnabled = BackgroundImportMenu.IsEnabled = false;
        int failed = 0;
        try
        {
            for (int index = 0; index < documents.Length; index++)
            {
                LibraryImportNotice.Text = $"正在准备导入文档的文字（{index + 1}/{documents.Length}）…";
                LibraryImportNotice.Visibility = Visibility.Visible;
                try { await host.DocumentText.PrepareAsync(documents[index]); }
                catch (Exception error) when (DocumentTextCache.IsReadError(error)) { failed++; }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _importing = false;
            LibraryImportNotice.Text = $"已导入文件。{failed} 份文档的文字准备失败。";
            LibraryImportNotice.Visibility = failed == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (host.IsLoaded)
                host.NotifyLibraryChanged();
        }
    }

    private void OpenRecoveryEntry(LibraryEntry entry)
    {
        string itemType = entry.IsPage ? "文件" : "文件夹";
        if (MessageBox.Show(Host, $"是否恢复该{itemType}？", $"恢复{itemType}",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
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
        if (MessageBox.Show(Host, $"彻底删除{selection}？此操作不可撤回。", "彻底删除",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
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
