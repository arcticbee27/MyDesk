using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MyDesk;

public partial class DeskPane : UserControl
{
    public static readonly DependencyProperty IsSplitModeProperty = DependencyProperty.Register(
        nameof(IsSplitMode), typeof(bool), typeof(DeskPane), new PropertyMetadata(false));

    public bool IsSplitMode
    {
        get => (bool)GetValue(IsSplitModeProperty);
        private set => SetValue(IsSplitModeProperty, value);
    }

    public static readonly DependencyProperty SettingsButtonVisibilityProperty = DependencyProperty.Register(
        nameof(SettingsButtonVisibility), typeof(Visibility), typeof(DeskPane), new PropertyMetadata(Visibility.Visible));

    public Visibility SettingsButtonVisibility
    {
        get => (Visibility)GetValue(SettingsButtonVisibilityProperty);
        internal set => SetValue(SettingsButtonVisibilityProperty, value);
    }

    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly MarkdownPreview _renderer = new();
    internal NoteBuffer? Note { get; private set; }
    private MainWindow Host => (MainWindow)Window.GetWindow(this);
    private string? _path => Note?.Path;
    private bool _markdown => _path is not null && NoteFiles.IsMarkdown(_path);
    private bool _showPreview = true;
    private bool _loading;
    private double _minimumEditorColumn = 225;
    private GridLength _previewWidth = new(1, GridUnitType.Star);
    private CommandBinding? _splitUndoBinding;
    private CommandBinding? _splitRedoBinding;

    public DeskPane()
    {
        InitializeComponent();
        InitializeMarkdownEditing();
        _previewTimer.Tick += RenderPreview;
        Loaded += (_, _) =>
        {
            string version = Host.VersionText;
            LibraryVersionLabel.Text = EditorVersionLabel.Text = version;
            LibraryVersionLabel.Visibility = EditorVersionLabel.Visibility =
                version.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowLibrary(focus: false);
        };
    }

    internal void PrepareSplit()
    {
        IsSplitMode = true;
        SplitButton.ToolTip = "取消分屏";
        System.Windows.Automation.AutomationProperties.SetName(SplitButton, "取消分屏");
        LibraryToolbar.Padding = new Thickness(10, 8, 10, 8);
        LibraryCard.Margin = new Thickness(12, 16, 12, 16);
        LibraryCard.Padding = new Thickness(14, 16, 14, 16);
        EditorColumn.MinWidth = _minimumEditorColumn = 120;
        EditorWorkspaceColumn.MinWidth = 120;
        _minimumEditorSearchColumn = 150;
        _editorSearchWidth = new GridLength(0.65, GridUnitType.Star);
        if (_editorSearchPane is not null)
        {
            EditorSearchColumn.MinWidth = _minimumEditorSearchColumn;
            EditorSearchColumn.Width = _editorSearchWidth;
        }
        UpdatePreviewLayout();
        if (_splitUndoBinding is null)
        {
            _splitUndoBinding = new CommandBinding(ApplicationCommands.Undo,
                (_, _) => StepUndo(redo: false), (_, e) => e.CanExecute = Note?.CanUndo == true);
            _splitRedoBinding = new CommandBinding(ApplicationCommands.Redo,
                (_, _) => StepUndo(redo: true), (_, e) => e.CanExecute = Note?.CanRedo == true);
            Editor.CommandBindings.Add(_splitUndoBinding);
            Editor.CommandBindings.Add(_splitRedoBinding);
        }
        if (Note is not null)
        {
            Editor.IsUndoEnabled = false;
            RefreshUndoButtons();
        }
    }

    internal void LeaveSplit()
    {
        IsSplitMode = false;
        SplitButton.ToolTip = "分屏";
        System.Windows.Automation.AutomationProperties.SetName(SplitButton, "分屏");
        LibraryToolbar.Padding = new Thickness(20, 8, 20, 8);
        LibraryCard.Margin = new Thickness(30, 24, 30, 24);
        LibraryCard.Padding = new Thickness(24, 21, 24, 21);
        EditorColumn.MinWidth = _minimumEditorColumn = 225;
        EditorWorkspaceColumn.MinWidth = 180;
        _minimumEditorSearchColumn = 220;
        _editorSearchWidth = new GridLength(300);
        if (_editorSearchPane is not null)
        {
            EditorSearchColumn.MinWidth = _minimumEditorSearchColumn;
            EditorSearchColumn.Width = _editorSearchWidth;
        }
        if (_splitUndoBinding is not null)
        {
            Editor.CommandBindings.Remove(_splitUndoBinding);
            Editor.CommandBindings.Remove(_splitRedoBinding!);
            _splitUndoBinding = null;
            _splitRedoBinding = null;
        }
        Editor.IsUndoEnabled = true;
        UpdatePreviewLayout();
        RefreshUndoButtons();
        if (EditorView.Visibility == Visibility.Visible)
            Host.SetPaneTitle($"MyDesk · {FileLabel.Text}");
        else if (DocumentView.Visibility == Visibility.Visible)
            Host.SetPaneTitle($"MyDesk — {DocumentName.Text}");
        else
            Host.SetPaneTitle(_browseFolder is null ? "MyDesk · 科目" : $"MyDesk · {LibraryHeading.Text}");
    }

    private void Split_Click(object sender, RoutedEventArgs e) => Host.ToggleSplit();

    private void Settings_Click(object sender, RoutedEventArgs e) => Host.OpenSettings((Button)sender);

    private void FocusEditor() => Editor.Focus();

    private void Pane_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsKeyboardFocusWithin)
            return;

        var previousFocus = Keyboard.FocusedElement;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (IsVisible && IsMouseOver && Window.GetWindow(this) is { IsActive: true } &&
                ReferenceEquals(Keyboard.FocusedElement, previousFocus))
                FocusCurrentView();
        }));
    }

    internal void FocusCurrentView()
    {
        if (EditorView.IsVisible)
            FocusEditor();
        else if (DocumentView.IsVisible)
            FocusDocument();
        else
            LibraryEntries.Focus();
    }

    private void OpenNoteFile(string path)
    {
        try
        {
            if (!NoteFiles.IsEditable(path))
            {
                throw new IOException("请选择 .md 或 .txt 文件。");
            }

            var note = Host.FindOpenNote(path);
            if (note is null)
            {
                var content = NoteFiles.Read(path);
                note = new(path, content.Text, content.Encoding, content.LineEnding);
            }
            AttachNote(note);
            ShowEditor();
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowError("打开文件失败", error.Message);
        }
    }

    private void Save_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        SaveNote();
        if (e.OriginalSource is Button)
            FocusEditor();
    }

    private void SaveAs_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        SaveNote(saveAs: true);
        if (e.OriginalSource is Button)
            FocusEditor();
    }

    private string? GetSaveDirectory(string? target)
    {
        if (target is not null)
        {
            return Path.GetDirectoryName(target);
        }

        string directory = _browseFolder ?? _library.Root;
        if (!Directory.Exists(directory))
        {
            directory = _library.Root;
        }
        try
        {
            return Directory.CreateDirectory(directory).FullName;
        }
        catch (Exception error) when (IsFileError(error))
        {
            return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }
    }

    private bool SaveNote(bool saveAs = false)
    {
        if (Note is not { } note)
        {
            return false;
        }

        string target = note.Path;
        if (saveAs)
        {
            var dialog = new SaveFileDialog
            {
                Title = "另存笔记",
                FileName = Path.GetFileNameWithoutExtension(target),
                InitialDirectory = GetSaveDirectory(target),
                Filter = "Markdown 文件 (*.md)|*.md|TXT 文件 (*.txt)|*.txt",
                FilterIndex = _markdown ? 1 : 2,
                AddExtension = true,
                OverwritePrompt = true
            };
            if (dialog.ShowDialog(Host) != true)
            {
                return false;
            }

            target = dialog.FileName;
        }

        var targetNote = Host.FindOpenNote(target);
        var copied = new List<string>();
        try
        {
            if (!NoteFiles.IsEditable(target))
            {
                throw new IOException("请使用 .md 或 .txt 扩展名。");
            }
            if (targetNote is not null && targetNote != note && targetNote.HasChanges)
            {
                throw new IOException("另一窗格在编辑此文件。请先保存该笔记，或选择其他文件名。");
            }

            NoteFiles.CopyReferencedAssets(note.Path, target, note.Text, copied);
            NoteFiles.Write(target, note.Text, note.Encoding, note.LineEnding);
        }
        catch (Exception error) when (IsFileError(error))
        {
            NoteFiles.RemoveCopiedAssets(copied);
            ShowError("保存文件失败", error.Message);
            return false;
        }

        if (!string.Equals(note.Path, target, StringComparison.OrdinalIgnoreCase))
        {
            targetNote ??= new(target, note.Text, note.Encoding, note.LineEnding);
            targetNote.ResetToSaved(note.Text, note.Encoding, note.LineEnding);
            AttachNote(targetNote);
        }
        else
        {
            targetNote = note;
            note.MarkSaved();
        }

        Host.NotifyNoteChanged(targetNote);
        Host.NotifyLibraryChanged();
        return true;
    }

    private void AttachNote(NoteBuffer? note)
    {
        Note = note;
        _renderer.ClearImages();
        _loading = true;
        Editor.IsUndoEnabled = false;
        Editor.Text = note?.Text ?? "";
        Editor.CaretIndex = 0;
        Editor.ScrollToHome();
        Editor.IsUndoEnabled = !Host.IsSplit;
        _loading = false;
        Preview.Document = null;
        UpdatePreviewLayout();
        RefreshLabels();
        if (note is null)
            CloseEditorSearchPane();
        else
            UpdateEditorSearchContext(note.Path);
    }

    internal void RefreshNote(bool moved = false)
    {
        if (Note is not { } note)
        {
            return;
        }

        if (moved)
        {
            _renderer.ClearImages();
            UpdatePreviewLayout();
            UpdateEditorSearchContext(note.Path);
        }
        if (!string.Equals(Editor.Text, note.Text, StringComparison.Ordinal))
        {
            int start = Editor.SelectionStart;
            int length = Editor.SelectionLength;
            double offset = Editor.VerticalOffset;
            _loading = true;
            Editor.Text = note.Text;
            start = Math.Min(start, Editor.Text.Length);
            Editor.Select(start, Math.Min(length, Editor.Text.Length - start));
            Editor.ScrollToVerticalOffset(offset);
            _loading = false;
        }

        RefreshLabels();
        SchedulePreview();
        _editorSearchPane?.NotifyNoteTextChanged();
    }

    internal bool ConfirmAbandon()
    {
        if (Note is not { HasChanges: true } note)
        {
            return true;
        }

        var response = MessageBox.Show(Host, $"「{Path.GetFileName(note.Path)}」有未保存的改动。是否保存？",
            "MyDesk", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes);
        return response == MessageBoxResult.No ||
            response == MessageBoxResult.Yes && SaveNote();
    }

    internal void ReleasePreviews()
    {
        CloseEditorSearchPane();
        CloseDocumentTextPane();
        ReleaseDocumentPreview();
        _previewTimer.Stop();
    }

    private void OpenButtonMenu_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.Placement = PlacementMode.Bottom;
        button.ContextMenu.IsOpen = true;
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        StepUndo(redo: false);
        Editor.Focus();
    }

    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        StepUndo(redo: true);
        Editor.Focus();
    }

    private void StepUndo(bool redo)
    {
        if (!Host.IsSplit)
        {
            if (redo)
                Editor.Redo();
            else
                Editor.Undo();
        }
        else if (Note is { } note)
        {
            note.Step(redo);
            Host.NotifyNoteChanged(note);
        }
    }

    private void InsertImage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "插入本地图片",
            Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.tif;*.tiff)|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.tif;*.tiff"
        };
        bool accepted = dialog.ShowDialog(Host) == true;
        FocusEditor();
        if (!accepted || !EnsureSavedForImage())
        {
            return;
        }

        try
        {
            string name = Path.GetFileNameWithoutExtension(dialog.FileName);
            string path = NoteFiles.ImportImage(_path!, dialog.FileName);
            InsertImageReference(path, name);
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowError("插入图片失败", error.Message);
        }
    }

    private void Draw_Click(object sender, RoutedEventArgs e)
    {
        var drawing = new DrawingWindow { Owner = Host };
        bool accepted = drawing.ShowDialog() == true;
        FocusEditor();
        if (!accepted || drawing.Image is null || !EnsureSavedForImage())
        {
            return;
        }

        try
        {
            using var png = new MemoryStream(drawing.Image, writable: false);
            var reference = NoteFiles.AddImage(_path!, "drawing.png", png);
            InsertImageReference(reference, "手绘草图");
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowError("插入草图失败", error.Message);
        }
    }

    private void InsertImageReference(string path, string alt)
    {
        string reference = NoteFiles.ImageReference(path, alt, _markdown);
        if (!_markdown)
        {
            int start = Editor.SelectionStart;
            int end = start + Editor.SelectionLength;
            string before = start > 0 && Editor.Text[start - 1] != '\n' ? Environment.NewLine : "";
            string after = end < Editor.Text.Length && Editor.Text[end] != '\r' && Editor.Text[end] != '\n'
                ? Environment.NewLine : "";
            reference = before + reference + after;
        }

        InsertAtCursor(reference);
        if (_markdown)
        {
            RenderPreviewNow();
        }
    }

    private bool EnsureSavedForImage()
    {
        if (_path is not null)
        {
            return true;
        }

        MessageBox.Show(Host, "先保存笔记，以便把图片放在笔记旁边。", "插入图片",
            MessageBoxButton.OK, MessageBoxImage.Information);
        return SaveNote();
    }

    private void InsertCode_Click(object sender, RoutedEventArgs e)
    {
        string language = (string)((MenuItem)sender).Tag;
        var block = NoteFiles.CodeBlock(Editor.SelectedText, language);
        int index = Editor.SelectionStart;
        string prefix = index > 0 && Editor.Text[index - 1] != '\n' ? Environment.NewLine : "";
        InsertAtCursor(prefix + block.Text, prefix.Length + block.CaretOffset);
    }

    private void InsertAtCursor(string text, int? caretOffset = null)
    {
        int index = Editor.SelectionStart;
        Editor.BeginChange();
        try
        {
            Editor.SelectedText = text;
            Editor.CaretIndex = index + (caretOffset ?? text.Length);
        }
        finally
        {
            Editor.EndChange();
        }

        Editor.Focus();
    }

    private void Editor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || Note is not { } note || StatusLabel is null)
        {
            return;
        }

        note.SetText(Editor.Text, recordEdit: Host.IsSplit);
        Host.NotifyNoteChanged(note);
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RefreshUndoButtons));
    }

    private void RefreshLabels()
    {
        string name = _path is null ? $"未命名.{(_markdown ? "md" : "txt")}" : Path.GetFileName(_path);
        bool changed = Note?.HasChanges == true;
        FileLabel.Text = changed ? $"{name} *" : name;
        if (EditorView.Visibility == Visibility.Visible)
            Host.SetPaneTitle($"MyDesk · {FileLabel.Text}");
        FormatLabel.Text = _markdown ? "Markdown" : "TXT";
        StatusLabel.Text = changed ? "有未保存的改动" : _path is null ? "尚未保存" : "已保存";
        CountLabel.Text = $"{Editor.Text.EnumerateRunes().Count():N0} 字符";
        CodeButton.Visibility = _markdown ? Visibility.Visible : Visibility.Collapsed;
        RefreshUndoButtons();
    }

    private void RefreshUndoButtons()
    {
        UndoButton.IsEnabled = Host.IsSplit ? Note?.CanUndo == true : Editor.CanUndo;
        RedoButton.IsEnabled = Host.IsSplit ? Note?.CanRedo == true : Editor.CanRedo;
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        _showPreview = !_showPreview;
        UpdatePreviewLayout();
        FocusEditor();
    }

    private void UpdatePreviewLayout()
    {
        bool visible = _markdown && _showPreview;
        if (!visible && PreviewColumn.Width.Value > 0)
        {
            _previewWidth = PreviewColumn.Width;
        }

        PreviewButton.Visibility = _markdown ? Visibility.Visible : Visibility.Collapsed;
        PreviewButton.Content = visible ? "隐藏预览" : "显示预览";
        PreviewPane.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        PaneSplitter.Visibility = PreviewPane.Visibility;
        PreviewColumn.MinWidth = visible ? _minimumEditorColumn : 0;
        if (!visible || PreviewColumn.Width.Value == 0)
        {
            PreviewColumn.Width = visible ? _previewWidth : new GridLength(0);
        }
        GutterColumn.Width = new GridLength(visible ? 9 : 0);
        SchedulePreview();
    }

    private void Preview_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && IsLoaded)
        {
            SchedulePreview();
        }
    }

    private void SchedulePreview()
    {
        _previewTimer.Stop();
        if (_markdown && _showPreview && EditorView.Visibility == Visibility.Visible)
        {
            _previewTimer.Start();
        }
    }

    private void RenderPreview(object? sender, EventArgs e)
    {
        _previewTimer.Stop();
        string text = Editor.Text;
        bool empty = string.IsNullOrWhiteSpace(text);
        var scroll = Preview.Template?.FindName("PART_ContentHost", Preview) as ScrollViewer;
        double offset = scroll?.VerticalOffset ?? 0;
        Preview.Document = empty ? null : _renderer.Render(
            text,
            _path,
            Math.Max(120, Preview.ActualWidth - 56),
            OpenPreviewImage,
            ResizePreviewImage);
        if (offset > 0)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => scroll?.ScrollToVerticalOffset(offset)));
        }
    }

    private void ShowError(string title, string message) =>
        MessageBox.Show(Host, message, title, MessageBoxButton.OK, MessageBoxImage.Error);

    private static bool IsFileError(Exception error) =>
        error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
