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
            Title = Loc.Get("Str_Library_ImportTitle"),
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
            ShowError(Loc.Get("Str_Library_ImportFailedTitle"), error.Message);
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
        string title = entry.IsPage
            ? Loc.Get("Str_Library_RestoreFileTitle")
            : Loc.Get("Str_Library_RestoreFolderTitle");
        string msg = entry.IsPage
            ? Loc.Get("Str_Library_RestoreFileMsg")
            : Loc.Get("Str_Library_RestoreFolderMsg");
        if (ConfirmDialog.Show(Host, title, msg,
                confirmText: Loc.Get("Str_Common_Restore"), tone: ConfirmDialogTone.Question))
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
            ShowError(Loc.Get("Str_Library_RestoreFailedTitle"), error.Message);
        }
    }

    private void PurgeLibraryEntries(IReadOnlyList<LibraryEntry> entries, bool finishBatch = false)
    {
        if (entries.Count == 0)
            return;

        string message = entries.Count == 1
            ? Loc.Format("Str_Library_PurgeSingleMsgFormat", entries[0].Name)
            : Loc.Format("Str_Library_PurgeMultiMsgFormat", entries.Count);
        if (!ConfirmDialog.Show(Host, Loc.Get("Str_Library_Purge"), message,
                confirmText: Loc.Get("Str_Library_Purge"), isDanger: true))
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
            ShowError(Loc.Get("Str_Library_PurgeFailedTitle"), error.Message);
        }
    }
}
