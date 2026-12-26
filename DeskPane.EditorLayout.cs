using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace MyDesk;

public partial class DeskPane
{
    public static readonly DependencyProperty HasUnsavedChangesProperty = DependencyProperty.Register(
        nameof(HasUnsavedChanges), typeof(bool), typeof(DeskPane), new PropertyMetadata(false));

    public bool HasUnsavedChanges
    {
        get => (bool)GetValue(HasUnsavedChangesProperty);
        private set => SetValue(HasUnsavedChangesProperty, value);
    }

    public static readonly DependencyProperty OutlineOpenProperty = DependencyProperty.Register(
        nameof(OutlineOpen), typeof(bool), typeof(DeskPane), new PropertyMetadata(false));

    public bool OutlineOpen
    {
        get => (bool)GetValue(OutlineOpenProperty);
        private set => SetValue(OutlineOpenProperty, value);
    }

    public static readonly DependencyProperty SyncScrollEnabledProperty = DependencyProperty.Register(
        nameof(SyncScrollEnabled), typeof(bool), typeof(DeskPane), new PropertyMetadata(false));

    public bool SyncScrollEnabled
    {
        get => (bool)GetValue(SyncScrollEnabledProperty);
        private set => SetValue(SyncScrollEnabledProperty, value);
    }

    public static readonly DependencyProperty PreviewOpenProperty = DependencyProperty.Register(
        nameof(PreviewOpen), typeof(bool), typeof(DeskPane), new PropertyMetadata(true));

    public bool PreviewOpen
    {
        get => (bool)GetValue(PreviewOpenProperty);
        private set => SetValue(PreviewOpenProperty, value);
    }

    private bool _overflowInsert;
    private bool _overflowEditMode;
    private bool _overflowPreview;
    private bool _overflowUndoRedo;
    private bool _overflowSplit;
    private bool _overflowOutline;

    private void EditorToolbar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
        {
            UpdateEditorToolbarLayout();
        }
    }

    internal void UpdateEditorToolbarLayout()
    {
        if (EditorToolbar is null || EditorBackButton is null)
        {
            return;
        }

        bool md = _markdown;
        double available = EditorToolbar.ActualWidth;
        if (available <= 0)
        {
            available = 900;
        }

        // Core always-visible buttons: Back, Save, Search, More (+ Settings if visible), plus min title width (~110px).
        const double buttonSlot = 41.0;
        double modeButtonSlot = Loc.IsEnglish ? 132.0 : 96.0;
        double fixedWidth = 28 + 110 + (4 * buttonSlot) + (SettingsButtonVisibility == Visibility.Visible ? buttonSlot : 0);

        // Optional buttons in priority order (first to hide when width is tight -> last to hide).
        bool wantOutline = md;
        bool wantSplit = true;
        bool wantUndoRedo = true;
        bool wantEditMode = md;
        bool wantPreview = false; // Superseded by EditModeButton (InstantRender / Source / SplitPreview).
        bool wantInsert = true;

        int optionalSlots =
            (wantOutline ? 1 : 0) +
            (wantSplit ? 1 : 0) +
            (wantUndoRedo ? 2 : 0) +
            (wantInsert ? 1 : 0);

        double needed = fixedWidth + optionalSlots * buttonSlot + (wantEditMode ? modeButtonSlot : 0);

        _overflowInsert = false;
        _overflowEditMode = false;
        _overflowPreview = false;
        _overflowUndoRedo = false;
        _overflowSplit = false;
        _overflowOutline = false;

        if (needed > available && wantInsert)
        {
            _overflowInsert = true;
            needed -= buttonSlot;
        }
        if (needed > available && wantUndoRedo)
        {
            _overflowUndoRedo = true;
            needed -= 2 * buttonSlot;
        }
        if (needed > available && wantSplit)
        {
            _overflowSplit = true;
            needed -= buttonSlot;
        }
        if (needed > available && wantOutline)
        {
            _overflowOutline = true;
            needed -= buttonSlot;
        }
        if (needed > available && wantEditMode)
        {
            _overflowEditMode = true;
            needed -= modeButtonSlot;
        }

        OutlineToggleButton.Visibility = wantOutline && !_overflowOutline ? Visibility.Visible : Visibility.Collapsed;
        UndoButton.Visibility = wantUndoRedo && !_overflowUndoRedo ? Visibility.Visible : Visibility.Collapsed;
        RedoButton.Visibility = wantUndoRedo && !_overflowUndoRedo ? Visibility.Visible : Visibility.Collapsed;
        InsertMenuButton.Visibility = wantInsert && !_overflowInsert ? Visibility.Visible : Visibility.Collapsed;
        EditModeButton.Visibility = wantEditMode && !_overflowEditMode ? Visibility.Visible : Visibility.Collapsed;
        PreviewToggleButton.Visibility = wantPreview && !_overflowPreview ? Visibility.Visible : Visibility.Collapsed;
        EditorSplitButton.Visibility = wantSplit && !_overflowSplit ? Visibility.Visible : Visibility.Collapsed;

        // Update tooltips to reflect live toggle states.
        EditModeButton.ToolTip = Loc.Format("Str_Editor_EditModeTooltipFormat", GetEditModeDisplayName(EditMode));
        if (EditModeText is not null)
        {
            EditModeText.Text = GetEditModeDisplayName(EditMode);
        }
        EditorSplitButton.ToolTip = IsSplitMode ? Loc.Get("Str_Common_ExitSplit") : Loc.Get("Str_Common_Split");
        OutlineToggleButton.ToolTip = OutlineOpen
            ? Loc.Get("Str_Editor_OutlineCollapseTooltip")
            : Loc.Get("Str_Editor_OutlineExpandTooltip");
    }

    private void InsertContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        Visibility mdVis = _markdown ? Visibility.Visible : Visibility.Collapsed;
        InsertMarkdownSeparator.Visibility = mdVis;
        InsertCodeMenuItem.Visibility = mdVis;
        InsertMathMenuItem.Visibility = mdVis;
        InsertTableMenuItem.Visibility = mdVis;
        InsertLinkMenuItem.Visibility = mdVis;
        InsertCoursewareLinkMenuItem.Visibility = mdVis;
        InsertExtendedMenuItem.Visibility = mdVis;
        InsertHrMenuItem.Visibility = mdVis;
    }

    private void MoreContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        bool md = _markdown;
        bool previewVisible = md && _showPreview;
        bool hasAnyOverflow = false;

        OverflowUndoItem.Visibility = _overflowUndoRedo ? Visibility.Visible : Visibility.Collapsed;
        OverflowRedoItem.Visibility = _overflowUndoRedo ? Visibility.Visible : Visibility.Collapsed;
        if (_overflowUndoRedo)
        {
            OverflowUndoItem.IsEnabled = UndoButton.IsEnabled;
            OverflowRedoItem.IsEnabled = RedoButton.IsEnabled;
            hasAnyOverflow = true;
        }

        OverflowOutlineItem.Visibility = md && _overflowOutline ? Visibility.Visible : Visibility.Collapsed;
        if (md && _overflowOutline)
        {
            OverflowOutlineItem.IsChecked = OutlineOpen;
            hasAnyOverflow = true;
        }

        OverflowInsertItem.Visibility = _overflowInsert ? Visibility.Visible : Visibility.Collapsed;
        if (_overflowInsert)
        {
            Visibility mdVis = md ? Visibility.Visible : Visibility.Collapsed;
            OverflowInsertMdSep.Visibility = mdVis;
            OverflowInsertCodeItem.Visibility = mdVis;
            OverflowInsertMathItem.Visibility = mdVis;
            OverflowInsertTableItem.Visibility = mdVis;
            OverflowInsertLinkItem.Visibility = mdVis;
            OverflowInsertCoursewareLinkItem.Visibility = mdVis;
            OverflowInsertExtendedItem.Visibility = mdVis;
            OverflowInsertHrItem.Visibility = mdVis;
            hasAnyOverflow = true;
        }

        OverflowEditModeItem.Visibility = md && _overflowEditMode ? Visibility.Visible : Visibility.Collapsed;
        if (md && _overflowEditMode)
        {
            OverflowModeInstantItem.IsChecked = EditMode == MarkdownEditMode.InstantRender;
            OverflowModeSourceItem.IsChecked = EditMode == MarkdownEditMode.Source;
            OverflowModeSplitItem.IsChecked = EditMode == MarkdownEditMode.SplitPreview;
            hasAnyOverflow = true;
        }

        OverflowPreviewItem.Visibility = md && _overflowPreview ? Visibility.Visible : Visibility.Collapsed;
        if (md && _overflowPreview)
        {
            OverflowPreviewItem.Header = previewVisible
                ? Loc.Get("Str_Editor_HidePreview")
                : Loc.Get("Str_Editor_ShowPreview");
            OverflowPreviewItem.IsChecked = previewVisible;
            hasAnyOverflow = true;
        }

        OverflowSplitItem.Visibility = _overflowSplit ? Visibility.Visible : Visibility.Collapsed;
        if (_overflowSplit)
        {
            OverflowSplitItem.Header = IsSplitMode
                ? Loc.Get("Str_Common_ExitSplit")
                : Loc.Get("Str_Common_Split");
            OverflowSplitItem.IsChecked = IsSplitMode;
            hasAnyOverflow = true;
        }

        OverflowSeparator.Visibility = hasAnyOverflow ? Visibility.Visible : Visibility.Collapsed;

        bool hasFile = !string.IsNullOrWhiteSpace(_path) && File.Exists(_path);
        CopyPathMenuItem.IsEnabled = !string.IsNullOrWhiteSpace(_path);
        RevealInExplorerMenuItem.IsEnabled = hasFile;
    }

    private void InsertInlineMathMenu_Click(object sender, RoutedEventArgs e)
    {
        if (!_markdown || Editor.IsReadOnly)
        {
            return;
        }

        string text = Note?.Text ?? Editor.Text;
        if (MarkdownFormatHandler.TryApply(MarkdownFormatCommand.InlineMath, text,
            GetActiveSelectionStart(), GetActiveSelectionLength(), Environment.NewLine, out TextEdit edit))
        {
            ApplyEditorEdit(edit, renderPreviewImmediately: true);
            FocusEditor();
        }
    }

    private void InsertDisplayMathMenu_Click(object sender, RoutedEventArgs e)
    {
        if (!_markdown || Editor.IsReadOnly)
        {
            return;
        }

        string text = Note?.Text ?? Editor.Text;
        if (MarkdownFormatHandler.TryApply(MarkdownFormatCommand.DisplayMath, text,
            GetActiveSelectionStart(), GetActiveSelectionLength(), Environment.NewLine, out TextEdit edit))
        {
            ApplyEditorEdit(edit, renderPreviewImmediately: true);
            FocusEditor();
        }
    }

    private void InsertTableMenu_Click(object sender, RoutedEventArgs e)
    {
        if (!_markdown || Editor.IsReadOnly)
        {
            return;
        }

        var dialog = new TableInsertDialog(Host);
        bool accepted = dialog.ShowDialog() == true;
        FocusEditor();
        if (!accepted)
        {
            return;
        }

        string text = Note?.Text ?? Editor.Text;
        var edit = MarkdownFormatHandler.InsertTableWithSize(
            text,
            GetActiveSelectionStart(),
            GetActiveSelectionLength(),
            dialog.RowCount,
            dialog.ColumnCount,
            Environment.NewLine);
        ApplyEditorEdit(edit, renderPreviewImmediately: true);
    }

    private void InsertLinkMenu_Click(object sender, RoutedEventArgs e)
    {
        if (!_markdown || Editor.IsReadOnly)
        {
            return;
        }

        string text = Note?.Text ?? Editor.Text;
        if (MarkdownFormatHandler.TryApply(MarkdownFormatCommand.Link, text,
            GetActiveSelectionStart(), GetActiveSelectionLength(), Environment.NewLine, out TextEdit edit))
        {
            ApplyEditorEdit(edit, renderPreviewImmediately: true);
            FocusEditor();
        }
    }

    private void InsertCoursewareLink_Click(object sender, RoutedEventArgs e)
    {
        OpenInsertCoursewareLinkDialog();
    }

    internal void OpenInsertCoursewareLinkDialog()
    {
        if (!_markdown || Editor.IsReadOnly)
        {
            return;
        }

        var openCourseware = Host.GetOtherPane(this)?.GetOpenCoursewareState();
        var dialog = new CoursewareLinkDialog(Host, _path, openCourseware);
        bool accepted = dialog.ShowDialog() == true;
        FocusEditor();
        if (!accepted || string.IsNullOrWhiteSpace(dialog.SelectedDocumentPath))
        {
            return;
        }

        string markdownLink = CoursewareLinkParser.BuildMarkdownLink(
            dialog.SelectedDocumentPath,
            dialog.SelectedPage,
            _path,
            _library.Root,
            dialog.SelectedLabel);
        InsertCoursewareMarkdownLink(markdownLink, focusEditor: true);
    }

    private void InsertFormatCommand_Click(object sender, RoutedEventArgs e)
    {
        if (!_markdown || Editor.IsReadOnly || sender is not MenuItem { Tag: string cmdName })
        {
            return;
        }

        string text = Note?.Text ?? Editor.Text;
        if (Enum.TryParse(cmdName, out MarkdownFormatCommand command) &&
            MarkdownFormatHandler.TryApply(command, text, GetActiveSelectionStart(), GetActiveSelectionLength(),
                Environment.NewLine, out TextEdit edit))
        {
            ApplyEditorEdit(edit, renderPreviewImmediately: true);
            FocusEditor();
        }
    }

    private void InsertHorizontalRuleMenu_Click(object sender, RoutedEventArgs e)
    {
        if (!_markdown || Editor.IsReadOnly)
        {
            return;
        }

        string text = Note?.Text ?? Editor.Text;
        var edit = MarkdownFormatHandler.InsertHorizontalRule(
            text, GetActiveSelectionStart(), GetActiveSelectionLength(), Environment.NewLine);
        ApplyEditorEdit(edit, renderPreviewImmediately: true);
        FocusEditor();
    }

    private void CopyFilePath_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_path))
        {
            return;
        }

        try
        {
            Clipboard.SetText(_path);
            StatusLabel.Text = Loc.Get("Str_Editor_CopiedFilePath");
        }
        catch (ExternalException error)
        {
            ShowError(Loc.Get("Str_Editor_CopyPathFailedTitle"), error.Message);
        }
    }

    private void RevealInExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_path) || !File.Exists(_path))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{_path}\"",
                UseShellExecute = true
            });
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            ShowError(Loc.Get("Str_Editor_RevealFailedTitle"), error.Message);
        }
    }

    private void WordCount_Click(object sender, RoutedEventArgs e)
    {
        string name = _path is null
            ? $"{Loc.Get("Str_Common_Untitled")}.{(_markdown ? "md" : "txt")}"
            : Path.GetFileName(_path);
        var dialog = new WordCountDialog(Host, name, Editor.Text);
        dialog.ShowDialog();
        FocusEditor();
    }

    private void ScrollToTop_Click(object sender, RoutedEventArgs e)
    {
        JumpToDocumentBoundary(toBottom: false);
        FocusEditor();
    }

    private void ScrollToBottom_Click(object sender, RoutedEventArgs e)
    {
        JumpToDocumentBoundary(toBottom: true);
        FocusEditor();
    }

    private void Editor_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (CaretPositionLabel is null)
        {
            return;
        }

        UpdateCaretStatus();
        if (!_loading && !_restoringState)
        {
            UpdateActiveOutlineFromCaret();
            ScheduleDocumentStateSave();
        }
    }

    internal void UpdateCaretStatus()
    {
        string text = Note?.Text ?? Editor.Text;
        int caret = Math.Clamp(GetActiveCaretIndex(), 0, text.Length);
        (int line, int column) = ComputeLineColumn(text, caret);
        CaretPositionLabel.Text = Loc.Format("Str_Editor_CaretPosFormat", line, column);

        int selStart = Math.Clamp(GetActiveSelectionStart(), 0, text.Length);
        int selLen = Math.Clamp(GetActiveSelectionLength(), 0, text.Length - selStart);
        if (selLen > 0)
        {
            int selRunes = text.AsSpan(selStart, selLen)
                .ToString().EnumerateRunes().Count();
            SelectionCountLabel.Text = Loc.Format("Str_Editor_SelectionCountFormat", selRunes);
            SelectionCountSep.Visibility = SelectionCountLabel.Visibility = Visibility.Visible;
        }
        else
        {
            SelectionCountSep.Visibility = SelectionCountLabel.Visibility = Visibility.Collapsed;
        }

        UpdateStatusBarResponsive();
    }

    internal static (int Line, int Column) ComputeLineColumn(string text, int caret)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        int line = 1;
        int lastBreak = -1;
        for (int i = 0; i < caret; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                line++;
                if (i + 1 < caret && text[i + 1] == '\n')
                {
                    i++;
                }
                lastBreak = i;
            }
            else if (c == '\n')
            {
                line++;
                lastBreak = i;
            }
        }

        int column = caret - lastBreak;
        return (line, Math.Max(1, column));
    }

    private void EditorStatusBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
        {
            UpdateStatusBarResponsive();
        }
    }

    private void UpdateStatusBarResponsive()
    {
        if (EditorStatusBar is null || CountLabel is null)
        {
            return;
        }

        double width = EditorStatusBar.ActualWidth;
        bool hasActiveSelection = GetActiveSelectionLength() > 0;
        double minEscHintWidth = hasActiveSelection ? 510 : 430;
        bool showEscHint = IsInstantRenderMode &&
                           InstantEditor.IsBlockEditing &&
                           (width <= 0 || width >= minEscHintWidth);
        if (EscHintLabel is not null && EscHintSep is not null)
        {
            EscHintLabel.Visibility = showEscHint ? Visibility.Visible : Visibility.Collapsed;
            EscHintSep.Visibility = showEscHint && !string.IsNullOrEmpty(StatusLabel?.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        if (width <= 0)
        {
            return;
        }

        bool showTotal = width >= 350;
        bool showCaret = width >= 260;

        TotalCountSep.Visibility = CountLabel.Visibility = showTotal ? Visibility.Visible : Visibility.Collapsed;
        CaretPositionLabel.Visibility = showCaret ? Visibility.Visible : Visibility.Collapsed;

        // Keep selection count visible whenever text is selected and space allows.
        bool hasSelection = hasActiveSelection && width >= 300;
        SelectionCountLabel.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
        SelectionCountSep.Visibility = hasSelection && showCaret ? Visibility.Visible : Visibility.Collapsed;
        if (!showCaret && !hasSelection)
        {
            TotalCountSep.Visibility = Visibility.Collapsed;
        }
    }
}
