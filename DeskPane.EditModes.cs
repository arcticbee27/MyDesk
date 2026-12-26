using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace MyDesk;

public partial class DeskPane
{
    public static readonly DependencyProperty EditModeProperty = DependencyProperty.Register(
        nameof(EditMode), typeof(MarkdownEditMode), typeof(DeskPane), new PropertyMetadata(MarkdownEditMode.SplitPreview));

    public MarkdownEditMode EditMode
    {
        get => (MarkdownEditMode)GetValue(EditModeProperty);
        private set => SetValue(EditModeProperty, value);
    }

    internal bool IsInstantRenderMode => _markdown && EditMode == MarkdownEditMode.InstantRender;
    internal bool IsSplitPreviewMode => _markdown && EditMode == MarkdownEditMode.SplitPreview;

    private double _savedInstantScrollOffset;
    private double _savedSourceScrollOffset;
    private double _savedSplitPreviewScrollOffset;
    private long _lastInstantOutlineTick;

    private void InitializeInstantEditor()
    {
        InstantEditor.DocumentTextEdited += InstantEditor_DocumentTextEdited;
        InstantEditor.CaretOrSelectionChanged += InstantEditor_CaretOrSelectionChanged;
        InstantEditor.BlockEditingStateChanged += _ => UpdateStatusBarResponsive();
        InstantEditor.VisibleTopLineChanged += InstantEditor_VisibleTopLineChanged;
        InstantEditor.ScrollOffsetChanged += offset =>
        {
            _savedInstantScrollOffset = offset;
            ScheduleDocumentStateSave();
        };
        InstantEditor.UndoRedoRequested += redo =>
        {
            StepUndo(redo);
            FocusEditor();
        };
        InstantEditor.ImageOpenRequested += OpenPreviewImage;
        InstantEditor.ImageResizeRequested += ResizePreviewImage;
        InstantEditor.ImageDeleteRequested += DeletePreviewImage;
        InstantEditor.TaskToggleRequested += TogglePreviewTask;
        InstantEditor.HeadingSelectRequested += item => JumpToHeading(new MarkdownOutlineNode(item, 0, true));
        InstantEditor.CoursewareLinkRequested += OnCoursewareLinkClicked;
        InstantEditor.StatusNoticeRequested += ShowTransientStatus;
        InstantEditor.InterceptKeyDown += InstantEditor_InterceptKeyDown;
        InstantEditor.InterceptTextInput += InstantEditor_InterceptTextInput;
        InstantEditor.InterceptPaste += InstantEditor_InterceptPaste;
        InstantEditor.ImageDropRequested += InstantEditor_ImageDropRequested;
        InstantEditor.ContextMenuRequested += (menu, tb, block) =>
            PopulateEditorContextMenu(menu, isInstantMode: true, targetTextBox: tb, instantBlock: block);
    }

    internal static string GetEditModeDisplayName(MarkdownEditMode mode) => mode switch
    {
        MarkdownEditMode.InstantRender => Loc.Get("Str_Settings_EditModeInstant"),
        MarkdownEditMode.Source => Loc.Get("Str_Settings_EditModeSource"),
        _ => Loc.Get("Str_Settings_EditModeSplit")
    };

    private void EditModeContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        ModeInstantMenuItem.IsChecked = EditMode == MarkdownEditMode.InstantRender;
        ModeSourceMenuItem.IsChecked = EditMode == MarkdownEditMode.Source;
        ModeSplitMenuItem.IsChecked = EditMode == MarkdownEditMode.SplitPreview;
    }

    private void SelectEditMode_Click(object sender, RoutedEventArgs e)
    {
        if (!_markdown || sender is not MenuItem { Tag: string tag } ||
            !Enum.TryParse(tag, out MarkdownEditMode mode))
        {
            return;
        }

        SetEditMode(mode, saveState: true, focusEditor: true);
    }

    internal void SetEditMode(MarkdownEditMode targetMode, bool saveState = true, bool focusEditor = true)
    {
        MarkdownEditMode effective = _markdown ? targetMode : MarkdownEditMode.Source;
        MarkdownEditMode previous = EditMode;

        // Capture outgoing caret, selection, and scroll position without touching document text.
        int currentCaret = GetActiveSelectionStart();
        int currentSelLen = GetActiveSelectionLength();
        int anchorLine = GetCurrentEditorTopSourceLine();

        if (previous == MarkdownEditMode.InstantRender)
        {
            _savedInstantScrollOffset = InstantEditor.CaptureScrollOffset();
        }
        else
        {
            EnsureScrollViewersAttached();
            _savedSourceScrollOffset = _editorScroll?.VerticalOffset ?? Editor.VerticalOffset;
            if (previous == MarkdownEditMode.SplitPreview)
            {
                _savedSplitPreviewScrollOffset = _previewScroll?.VerticalOffset ?? 0;
                CaptureEditorPreviewWidthRatio();
            }
        }

        EditMode = effective;
        _showPreview = effective == MarkdownEditMode.SplitPreview;
        PreviewOpen = _showPreview;
        if (EditModeText is not null)
        {
            EditModeText.Text = GetEditModeDisplayName(effective);
        }

        ApplyEditModeLayout();

        // Sync caret, selection, and scroll position into the target mode.
        string text = Note?.Text ?? Editor.Text;
        int safeCaret = Math.Clamp(currentCaret, 0, text.Length);
        int safeSelLen = Math.Clamp(currentSelLen, 0, text.Length - safeCaret);

        bool modeChanged = previous != effective;
        if (modeChanged)
        {
            // Clear stale scroll positions for the incoming mode so viewport tracks anchorLine.
            if (effective == MarkdownEditMode.InstantRender)
            {
                _savedInstantScrollOffset = 0;
            }
            else
            {
                _savedSourceScrollOffset = 0;
                if (effective == MarkdownEditMode.SplitPreview)
                {
                    _savedSplitPreviewScrollOffset = 0;
                }
            }
        }

        if (effective == MarkdownEditMode.InstantRender)
        {
            InstantEditor.LibraryRoot = _library.Root;
            InstantEditor.CoursewareJumpSide = Host.DocumentStates.CoursewareJumpSide;
            InstantEditor.SyncFromSource(text, _path, safeCaret, safeSelLen, preserveActiveEditor: false, focusActive: false);
            var snapshot = SharedMarkdownParseCache.GetOrParse(_path, text);
            _outlineItems = snapshot.Outline;
            _lineMap = snapshot.LineMap;
            _outlinePane?.UpdateHeadings(_outlineItems);

            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!IsInstantRenderMode)
                {
                    return;
                }

                if (!modeChanged && _savedInstantScrollOffset > 1)
                {
                    InstantEditor.RestoreScrollOffset(_savedInstantScrollOffset);
                }
                else if (anchorLine > 0)
                {
                    InstantEditor.ScrollToSourceLine(anchorLine);
                }
                else
                {
                    InstantEditor.ScrollToBoundary(toBottom: false);
                }

                if (focusEditor)
                {
                    InstantEditor.FocusEditor();
                }
                UpdateActiveOutlineForLine(anchorLine, scrollIntoView: false);
            }));
        }
        else
        {
            Editor.Select(safeCaret, safeSelLen);
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (IsInstantRenderMode)
                {
                    return;
                }

                EnsureScrollViewersAttached();
                if (_editorScroll is not null)
                {
                    if (!modeChanged && _savedSourceScrollOffset > 1)
                    {
                        _editorScroll.ScrollToVerticalOffset(Math.Min(_savedSourceScrollOffset, _editorScroll.ScrollableHeight));
                    }
                    else if (anchorLine > 0)
                    {
                        Editor.ScrollToLine(Math.Clamp(anchorLine, 0, Math.Max(0, Editor.LineCount - 1)));
                    }
                    else
                    {
                        _editorScroll.ScrollToVerticalOffset(0);
                    }
                }

                if (effective == MarkdownEditMode.SplitPreview && _previewScroll is not null)
                {
                    if (!modeChanged && _savedSplitPreviewScrollOffset > 1)
                    {
                        _previewScroll.ScrollToVerticalOffset(Math.Min(_savedSplitPreviewScrollOffset, _previewScroll.ScrollableHeight));
                    }
                    else if (anchorLine > 0)
                    {
                        SyncPreviewFromEditor(force: true);
                    }
                }

                if (focusEditor)
                {
                    Editor.Focus();
                }
            }));
        }

        UpdateCaretStatus();
        if (saveState && !_loading && !_restoringState)
        {
            ScheduleDocumentStateSave();
        }
    }

    private void ApplyEditModeLayout()
    {
        bool instant = IsInstantRenderMode;
        bool split = IsSplitPreviewMode;

        InstantEditorPane.Visibility = instant ? Visibility.Visible : Visibility.Collapsed;
        SourceEditorPane.Visibility = instant ? Visibility.Collapsed : Visibility.Visible;
        PreviewPane.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        PaneSplitter.Visibility = split ? Visibility.Visible : Visibility.Collapsed;

        PreviewOpen = split;
        if (EditModeText is not null)
        {
            EditModeText.Text = GetEditModeDisplayName(EditMode);
        }

        if (instant)
        {
            EditorColumn.MinWidth = 0;
            PreviewColumn.MinWidth = 0;
            EditorColumn.Width = new GridLength(1, GridUnitType.Star);
            GutterColumn.Width = new GridLength(0);
            PreviewColumn.Width = new GridLength(0);
        }
        else if (split)
        {
            EditorColumn.MinWidth = _minimumEditorColumn;
            PreviewColumn.MinWidth = _minimumEditorColumn;
            double ratio = Math.Clamp(_editorWidthRatio, 0.2, 0.8);
            EditorColumn.Width = new GridLength(ratio, GridUnitType.Star);
            GutterColumn.Width = new GridLength(9);
            PreviewColumn.Width = new GridLength(1.0 - ratio, GridUnitType.Star);
        }
        else
        {
            EditorColumn.MinWidth = _minimumEditorColumn;
            PreviewColumn.MinWidth = 0;
            EditorColumn.Width = new GridLength(1, GridUnitType.Star);
            GutterColumn.Width = new GridLength(0);
            PreviewColumn.Width = new GridLength(0);
        }

        UpdateOutlinePresentation();
        UpdateEditorToolbarLayout();
        UpdateStatusBarResponsive();

        if (!instant)
        {
            SchedulePreview();
        }
    }

    internal int GetActiveSelectionStart() =>
        IsInstantRenderMode ? InstantEditor.SelectionStart : Editor.SelectionStart;

    internal int GetActiveSelectionLength() =>
        IsInstantRenderMode ? InstantEditor.SelectionLength : Editor.SelectionLength;

    internal int GetActiveCaretIndex() =>
        IsInstantRenderMode ? InstantEditor.CaretOffset : Editor.CaretIndex;

    internal string GetActiveSelectedText()
    {
        string text = Note?.Text ?? Editor.Text;
        int start = Math.Clamp(GetActiveSelectionStart(), 0, text.Length);
        int len = Math.Clamp(GetActiveSelectionLength(), 0, text.Length - start);
        return text.Substring(start, len);
    }

    internal void RefreshInstantEditorTheme()
    {
        if (IsInstantRenderMode)
        {
            InstantEditor.RefreshThemeVisuals();
        }
    }

    private void InstantEditor_DocumentTextEdited(string nextFullText, int caretOffset, int selLen)
    {
        if (_loading || Note is not { } note)
        {
            return;
        }

        int prevCaret = Editor.CaretIndex;
        note.SetText(nextFullText, recordEdit: true, caretBefore: prevCaret, caretAfter: caretOffset);

        _loading = true;
        try
        {
            Editor.Text = nextFullText;
            int safeStart = Math.Clamp(caretOffset, 0, nextFullText.Length);
            int safeLen = Math.Clamp(selLen, 0, nextFullText.Length - safeStart);
            Editor.Select(safeStart, safeLen);
        }
        finally
        {
            _loading = false;
        }

        Host.NotifyNoteChanged(note);
        UpdateCaretStatus();
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RefreshUndoButtons));

        if (OutlineOpen)
        {
            SchedulePreview();
        }
    }

    private void InstantEditor_CaretOrSelectionChanged(int caretOffset, int selLen)
    {
        if (_loading)
        {
            return;
        }

        int safeStart = Math.Clamp(caretOffset, 0, Editor.Text.Length);
        int safeLen = Math.Clamp(selLen, 0, Editor.Text.Length - safeStart);
        _loading = true;
        try
        {
            Editor.Select(safeStart, safeLen);
        }
        finally
        {
            _loading = false;
        }

        UpdateCaretStatus();
        if (!_restoringState)
        {
            UpdateActiveOutlineFromCaret();
            ScheduleDocumentStateSave();
        }
    }

    private void InstantEditor_VisibleTopLineChanged(int topLine)
    {
        long now = Environment.TickCount64;
        if (now - _lastInstantOutlineTick >= 50)
        {
            _lastInstantOutlineTick = now;
            UpdateActiveOutlineForLine(topLine, scrollIntoView: true);
        }
    }

    private bool InstantEditor_InterceptKeyDown(KeyEventArgs e, int docStart, int selLen)
    {
        if (!_markdown || Editor.IsReadOnly)
        {
            return false;
        }

        Key key = ResolveEffectiveKey(e);
        ModifierKeys mods = Keyboard.Modifiers;
        string text = Note?.Text ?? Editor.Text;

        // 1. Markdown format shortcuts
        if (TryMapFormatShortcut(key, mods, out MarkdownFormatCommand command))
        {
            if (MarkdownFormatHandler.TryApply(command, text, docStart, selLen, Environment.NewLine, out TextEdit formatEdit))
            {
                ApplyEditorEdit(formatEdit, renderPreviewImmediately: true);
                return true;
            }
            return false;
        }

        // 2. Enter & Shift+Enter (code fence, list continuation, empty list exit)
        if (key == Key.Enter && mods is ModifierKeys.None or ModifierKeys.Shift)
        {
            bool shift = mods == ModifierKeys.Shift;
            if (!shift && MarkdownAutoPairHandler.TryHandleCodeFenceEnter(
                text, docStart, selLen, Environment.NewLine, out TextEdit fenceEdit))
            {
                ApplyEditorEdit(fenceEdit, renderPreviewImmediately: true);
                return true;
            }

            if (MarkdownListHandler.TryHandleEnter(
                text, docStart, selLen, shift, Environment.NewLine, out TextEdit enterEdit))
            {
                ApplyEditorEdit(enterEdit, renderPreviewImmediately: true);
                return true;
            }
            return false;
        }

        // 3. Tab & Shift+Tab (table cell navigation, then list hierarchy / 4-space indent)
        if (key == Key.Tab && mods is ModifierKeys.None or ModifierKeys.Shift)
        {
            if (MarkdownTableHandler.TryHandleTab(
                text, docStart, selLen, shiftPressed: mods == ModifierKeys.Shift, Environment.NewLine, out TextEdit tableTabEdit))
            {
                ApplyEditorEdit(tableTabEdit, renderPreviewImmediately: true);
                return true;
            }

            if (MarkdownListHandler.TryHandleTab(
                text, docStart, selLen, shiftPressed: mods == ModifierKeys.Shift, out TextEdit tabEdit))
            {
                ApplyEditorEdit(tabEdit, renderPreviewImmediately: true);
                return true;
            }
            return true;
        }

        // 4. Backspace (auto-pair delete, empty list cancel, ordered list renumber)
        if (key == Key.Back && mods == ModifierKeys.None)
        {
            if (MarkdownAutoPairHandler.TryHandleBackspace(text, docStart, selLen, out TextEdit pairBackEdit))
            {
                ApplyEditorEdit(pairBackEdit, renderPreviewImmediately: true);
                return true;
            }
            if (MarkdownListHandler.TryHandleBackspace(text, docStart, selLen, out TextEdit listBackEdit))
            {
                ApplyEditorEdit(listBackEdit, renderPreviewImmediately: true);
                return true;
            }
        }

        // 5. Delete (ordered list renumber)
        if (key == Key.Delete && mods == ModifierKeys.None)
        {
            if (MarkdownListHandler.TryHandleDelete(text, docStart, selLen, out TextEdit listDelEdit))
            {
                ApplyEditorEdit(listDelEdit, renderPreviewImmediately: true);
                return true;
            }
        }

        return false;
    }

    private bool InstantEditor_InterceptTextInput(string inputText, int docStart, int selLen)
    {
        if (!_markdown || Editor.IsReadOnly)
        {
            return false;
        }

        string text = Note?.Text ?? Editor.Text;
        if (MarkdownTableHandler.TryHandlePipeInput(text, docStart, selLen, inputText, out TextEdit pipeEdit))
        {
            ApplyEditorEdit(pipeEdit, renderPreviewImmediately: false);
            return true;
        }

        if (MarkdownAutoPairHandler.TryHandleTextInput(text, docStart, selLen, inputText, isImeComposing: false, out TextEdit edit))
        {
            ApplyEditorEdit(edit, renderPreviewImmediately: false);
            return true;
        }

        return false;
    }

    private bool InstantEditor_InterceptPaste(IDataObject data, int docStart, int selLen)
    {
        if (!_markdown || Editor.IsReadOnly)
        {
            return false;
        }

        string text = Note?.Text ?? Editor.Text;
        if (MarkdownImageHelper.HasPlainText(data))
        {
            try
            {
                string? clipText = data.GetData(DataFormats.UnicodeText) as string
                    ?? data.GetData(DataFormats.Text) as string;
                if (!string.IsNullOrEmpty(clipText) &&
                    !MarkdownContext.IsInsideFencedCodeBlock(text, docStart) &&
                    MarkdownTableHandler.TryConvertTsvToMarkdownTable(clipText, Environment.NewLine, out string mdTable))
                {
                    string prefix = docStart > 0 && text[docStart - 1] is not ('\r' or '\n') ? Environment.NewLine : "";
                    ApplyEditorEdit(new TextEdit(
                        docStart, selLen, prefix + mdTable,
                        docStart + prefix.Length + mdTable.Length, 0), renderPreviewImmediately: true);
                    return true;
                }
            }
            catch (Exception error) when (error is ExternalException or InvalidOperationException)
            {
            }
            return false;
        }

        if (MarkdownImageHelper.TryExtractClipboardImageBytes(data, out byte[] pngBytes))
        {
            if (!EnsureSavedForImage())
            {
                return true;
            }

            try
            {
                string reference = MarkdownImageHelper.SaveClipboardImageAsMarkdown(_path!, pngBytes);
                string prefix = docStart > 0 && text[docStart - 1] is not ('\r' or '\n') ? Environment.NewLine : "";
                ApplyEditorEdit(new TextEdit(
                    docStart, selLen, prefix + reference,
                    docStart + prefix.Length + reference.Length, 0), renderPreviewImmediately: true);
                // Re-render immediately so pasted image displays inline!
                InstantEditor.SyncFromSource(Note?.Text ?? Editor.Text, _path, docStart + prefix.Length + reference.Length, 0,
                    preserveActiveEditor: false, focusActive: false);
            }
            catch (Exception error) when (IsFileError(error))
            {
                ShowError(Loc.Get("Str_Editor_PasteImageFailedTitle"), error.Message);
            }
            return true;
        }

        if (MarkdownImageHelper.ExtractDroppedImageFiles(data, out string[] imageFiles, out _))
        {
            if (!EnsureSavedForImage())
            {
                return true;
            }

            try
            {
                string references = MarkdownImageHelper.ImportImagesAsMarkdown(_path!, imageFiles, Environment.NewLine);
                ApplyEditorEdit(new TextEdit(
                    docStart, selLen, references,
                    docStart + references.Length, 0), renderPreviewImmediately: true);
                InstantEditor.SyncFromSource(Note?.Text ?? Editor.Text, _path, docStart + references.Length, 0,
                    preserveActiveEditor: false, focusActive: false);
            }
            catch (Exception error) when (IsFileError(error))
            {
                ShowError(Loc.Get("Str_Editor_PasteImageFailedTitle"), error.Message);
            }
            return true;
        }

        return false;
    }

    private void InstantEditor_ImageDropRequested(DragEventArgs e, int docOffset)
    {
        if (!MarkdownImageHelper.ExtractDroppedImageFiles(e.Data, out string[] imageFiles, out int skipped))
        {
            return;
        }

        if (!EnsureSavedForImage())
        {
            return;
        }

        try
        {
            string references = MarkdownImageHelper.ImportImagesAsMarkdown(_path!, imageFiles, Environment.NewLine);
            ApplyEditorEdit(new TextEdit(docOffset, 0, references, docOffset + references.Length, 0), renderPreviewImmediately: true);
            InstantEditor.SyncFromSource(Note?.Text ?? Editor.Text, _path, docOffset + references.Length, 0,
                preserveActiveEditor: false, focusActive: false);

            if (skipped > 0)
            {
                StatusLabel.Text = Loc.Format("Str_Editor_DroppedImagesNoticeFormat", imageFiles.Length, skipped);
            }
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowError(Loc.Get("Str_Editor_DropImageFailedTitle"), error.Message);
        }
    }
}
