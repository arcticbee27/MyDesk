using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace MyDesk;

internal enum LibraryClipboardMode
{
    Copy,
    Cut
}

internal sealed record LibraryClipboardData(LibraryClipboardMode Mode, IReadOnlyList<LibraryEntry> Entries);

public partial class MainWindow : Window
{
    internal NoteLibrary Library { get; } = new(NoteFiles.DefaultSaveDirectory(AppContext.BaseDirectory));
    internal SearchHistory SearchHistory { get; }
    internal SearchHistory EditorSearchHistory { get; }
    internal DocumentStateStore DocumentStates { get; } = new();
    internal string VersionText { get; } = AppVersion.ReadLatest(AppContext.BaseDirectory);
    internal DocumentTextCache DocumentText { get; } = new();
    internal LibraryClipboardData? LibraryClipboard { get; set; }
    private readonly DispatcherTimer _recoveryTimer = new() { Interval = TimeSpan.FromHours(1) };
    private DeskPane? _rightPane;
    private Button? _settingsEntry;

    internal bool IsSplit => _rightPane is not null;
    internal IEnumerable<DeskPane> Panes
    {
        get
        {
            yield return LeftPane;
            if (_rightPane is not null)
                yield return _rightPane;
        }
    }

    public MainWindow()
    {
        SearchHistory = new(Library.Root, SearchHistory.LibraryFileName);
        EditorSearchHistory = new(Library.Root, SearchHistory.EditorFileName);
        Library.EntriesPurged += paths => DocumentStates.RemovePaths(paths);
        InitializeComponent();
        LeftPane.PaneSlot = 0;
        Rect workArea = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, workArea.Width);
        MinHeight = Math.Min(MinHeight, workArea.Height);
        Width = Math.Min(Width, workArea.Width);
        Height = Math.Min(Height, workArea.Height);
        _recoveryTimer.Tick += (_, _) => RefreshRecovery();
        Loaded += (_, _) =>
        {
            RefreshRecovery();
            _recoveryTimer.Start();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is HwndSource source)
            source.AddHook(OnWindowMessage);
    }

    private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmSettingChange = 0x001A;
        const int WmThemeChanged = 0x031A;
        if (message is WmSettingChange or WmThemeChanged)
        {
            var theme = ((App)Application.Current).Theme;
            if (theme.Mode == AppearanceMode.System)
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(theme.Refresh));
        }
        return IntPtr.Zero;
    }

    internal void OpenSettings(Button entry)
    {
        _settingsEntry = entry;
        Workspace.Visibility = Visibility.Hidden;
        Settings.Visibility = Visibility.Visible;
        Settings.FocusSelectedMode();
    }

    internal void CloseSettings()
    {
        Settings.Visibility = Visibility.Collapsed;
        Workspace.Visibility = Visibility.Visible;
        _settingsEntry?.Focus();
        _settingsEntry = null;
    }

    internal void ToggleSplit()
    {
        if (IsSplit)
            ExitSplit();
        else
            EnterSplit();
    }

    internal void EnterSplit()
    {
        if (IsSplit)
        {
            return;
        }

        bool leftInEditor = LeftPane.IsEditingNote;
        if (leftInEditor)
        {
            LeftPane.SaveCurrentDocumentState(immediate: true);
        }

        _rightPane = new DeskPane { PaneSlot = 1 };
        AutomationProperties.SetName(_rightPane, "右窗格");
        LeftPane.SettingsButtonVisibility = Visibility.Collapsed;
        LeftPane.PrepareSplit();
        _rightPane.PrepareSplit();
        LeftColumn.MinWidth = RightColumn.MinWidth = 300;
        LeftColumn.Width = new GridLength(1, GridUnitType.Star);
        RightColumn.Width = new GridLength(1, GridUnitType.Star);
        SplitGutter.Width = new GridLength(7);
        ScreenSplitter.Visibility = Visibility.Visible;
        RightPaneHost.Content = _rightPane;
        if (leftInEditor)
        {
            LeftPane.PreserveReadingPositionAcrossLayoutChange();
        }
        Title = "MyDesk";
    }

    internal void ExitSplit()
    {
        if (_rightPane is not { } rightPane)
        {
            return;
        }

        if (rightPane.Note is { } rightNote && LeftPane.Note != rightNote && !rightPane.ConfirmAbandon())
        {
            return;
        }

        rightPane.SaveCurrentDocumentState(immediate: true);
        LeftPane.SaveCurrentDocumentState(immediate: true);
        bool focusLeftPane = rightPane.IsKeyboardFocusWithin;
        rightPane.ReleasePreviews();
        RightPaneHost.Content = null;
        _rightPane = null;
        ScreenSplitter.Visibility = Visibility.Collapsed;
        SplitGutter.Width = new GridLength(0);
        RightColumn.MinWidth = 0;
        RightColumn.Width = new GridLength(0);
        LeftColumn.MinWidth = 0;
        LeftColumn.Width = new GridLength(1, GridUnitType.Star);
        LeftPane.SettingsButtonVisibility = Visibility.Visible;
        LeftPane.LeaveSplit();
        if (LeftPane.IsEditingNote)
        {
            LeftPane.PreserveReadingPositionAcrossLayoutChange();
        }
        if (focusLeftPane)
            LeftPane.FocusCurrentView();
    }

    internal void SetPaneTitle(string title)
    {
        if (!IsSplit)
            Title = title;
    }

    internal NoteBuffer? FindOpenNote(string path) => Panes.Select(pane => pane.Note)
        .FirstOrDefault(note => note is not null && string.Equals(note.Path, path, StringComparison.OrdinalIgnoreCase));

    internal void NotifyNoteChanged(NoteBuffer note)
    {
        foreach (var pane in Panes.Where(pane => pane.Note == note))
            pane.RefreshNote();
    }

    internal void NotifyLibraryChanged(IReadOnlyList<PathRelocation>? relocations = null)
    {
        if (relocations is { Count: > 0 })
        {
            DocumentStates.ApplyRelocations(relocations);
            foreach (var note in Panes.Select(pane => pane.Note).OfType<NoteBuffer>().Distinct())
                note.Path = PathRelocation.UpdatePath(relocations, note.Path)!;
        }

        foreach (var pane in Panes)
            pane.RefreshAfterLibraryChange(relocations);
    }

    private void RefreshRecovery()
    {
        try { Library.ReadRecent(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }

        foreach (var pane in Panes)
            pane.RefreshRecentView();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        var checkedNotes = new HashSet<NoteBuffer>();
        foreach (var pane in Panes)
        {
            if (pane.Note is { } note && checkedNotes.Add(note) && !pane.ConfirmAbandon())
            {
                e.Cancel = true;
                return;
            }
        }

        foreach (var pane in Panes)
        {
            pane.SaveCurrentDocumentState(immediate: true);
        }
        DocumentStates.SaveNow();

        _recoveryTimer.Stop();
        DocumentText.Stop();
        foreach (var pane in Panes)
            pane.ReleasePreviews();
    }
}
