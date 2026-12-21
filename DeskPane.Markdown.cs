using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MyDesk;

public partial class DeskPane
{
    private bool _isImeComposing;

    private void InitializeMarkdownEditing()
    {
        TextCompositionManager.AddPreviewTextInputStartHandler(Editor, Editor_PreviewTextInputStart);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(Editor, Editor_PreviewTextInputUpdate);
        TextCompositionManager.AddPreviewTextInputHandler(Editor, Editor_PreviewTextInput);

        CommandManager.AddPreviewCanExecuteHandler(Editor, Editor_PreviewPasteCanExecute);
        CommandManager.AddPreviewExecutedHandler(Editor, Editor_PreviewPasteExecuted);
        Editor.ContextMenuOpening += Editor_ContextMenuOpening;
    }

    private void Editor_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (Editor.ContextMenu is not { } menu)
        {
            return;
        }

        // Remove any previously added dynamic table menu items.
        for (int i = menu.Items.Count - 1; i >= 0; i--)
        {
            if (menu.Items[i] is FrameworkElement { Tag: "TableContextItem" })
            {
                menu.Items.RemoveAt(i);
            }
        }

        if (!_markdown || Editor.IsReadOnly || !MarkdownTableHandler.TryGetTableContext(Editor.Text, Editor.CaretIndex, out var tableCtx))
        {
            return;
        }

        menu.Items.Add(new Separator { Tag = "TableContextItem" });

        var tableMenu = new MenuItem { Header = "表格", Tag = "TableContextItem" };
        tableMenu.Items.Add(CreateTableMenuItem("在上方插入行", () => ApplyTableEdit((out TextEdit t) => MarkdownTableHandler.TryInsertRow(Editor.Text, Editor.CaretIndex, below: false, Environment.NewLine, out t))));
        tableMenu.Items.Add(CreateTableMenuItem("在下方插入行", () => ApplyTableEdit((out TextEdit t) => MarkdownTableHandler.TryInsertRow(Editor.Text, Editor.CaretIndex, below: true, Environment.NewLine, out t))));
        var delRow = CreateTableMenuItem("删除当前行", () => ApplyTableEdit((out TextEdit t) => MarkdownTableHandler.TryDeleteRow(Editor.Text, Editor.CaretIndex, Environment.NewLine, out t)));
        delRow.IsEnabled = tableCtx.CurrentRow >= 2;
        tableMenu.Items.Add(delRow);

        tableMenu.Items.Add(new Separator());
        tableMenu.Items.Add(CreateTableMenuItem("在左侧插入列", () => ApplyTableEdit((out TextEdit t) => MarkdownTableHandler.TryInsertColumn(Editor.Text, Editor.CaretIndex, right: false, Environment.NewLine, out t))));
        tableMenu.Items.Add(CreateTableMenuItem("在右侧插入列", () => ApplyTableEdit((out TextEdit t) => MarkdownTableHandler.TryInsertColumn(Editor.Text, Editor.CaretIndex, right: true, Environment.NewLine, out t))));
        var delCol = CreateTableMenuItem("删除当前列", () => ApplyTableEdit((out TextEdit t) => MarkdownTableHandler.TryDeleteColumn(Editor.Text, Editor.CaretIndex, Environment.NewLine, out t)));
        delCol.IsEnabled = tableCtx.ColumnCount > 1;
        tableMenu.Items.Add(delCol);

        tableMenu.Items.Add(new Separator());
        var alignMenu = new MenuItem { Header = "列对齐方式" };
        alignMenu.Items.Add(CreateTableMenuItem("左对齐", () => ApplyTableEdit((out TextEdit t) => MarkdownTableHandler.TrySetColumnAlignment(Editor.Text, Editor.CaretIndex, TableAlignment.Left, Environment.NewLine, out t))));
        alignMenu.Items.Add(CreateTableMenuItem("居中对齐", () => ApplyTableEdit((out TextEdit t) => MarkdownTableHandler.TrySetColumnAlignment(Editor.Text, Editor.CaretIndex, TableAlignment.Center, Environment.NewLine, out t))));
        alignMenu.Items.Add(CreateTableMenuItem("右对齐", () => ApplyTableEdit((out TextEdit t) => MarkdownTableHandler.TrySetColumnAlignment(Editor.Text, Editor.CaretIndex, TableAlignment.Right, Environment.NewLine, out t))));
        tableMenu.Items.Add(alignMenu);

        tableMenu.Items.Add(new Separator());
        tableMenu.Items.Add(CreateTableMenuItem("复制表格 (Markdown)", () =>
        {
            if (MarkdownTableHandler.TryExtractTableMarkdown(Editor.Text, Editor.CaretIndex, out string md))
            {
                try
                {
                    Clipboard.SetText(md);
                    ShowTransientStatus("已复制 Markdown 表格");
                }
                catch (ExternalException)
                {
                }
            }
        }));

        menu.Items.Add(tableMenu);
    }

    private delegate bool TableEditFactory(out TextEdit edit);

    private void ApplyTableEdit(TableEditFactory factory)
    {
        if (factory(out TextEdit edit))
        {
            ApplyEditorEdit(edit, renderPreviewImmediately: true);
            Editor.Focus();
        }
    }

    private static MenuItem CreateTableMenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private void Editor_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _isImeComposing = false;
    }

    private void Editor_PreviewTextInputStart(object sender, TextCompositionEventArgs e)
    {
        _isImeComposing = !string.IsNullOrEmpty(e.TextComposition?.CompositionText);
    }

    private void Editor_PreviewTextInputUpdate(object sender, TextCompositionEventArgs e)
    {
        _isImeComposing = !string.IsNullOrEmpty(e.TextComposition?.CompositionText);
    }

    private void Editor_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        bool wasComposing = _isImeComposing;
        _isImeComposing = false;

        if (!_markdown || Editor.IsReadOnly || !Editor.IsKeyboardFocused)
        {
            return;
        }

        // If IME just finished committing a multi-character word/pair, pass straight through.
        if (wasComposing && e.Text.Length != 1)
        {
            return;
        }

        if (MarkdownAutoPairHandler.TryHandleTextInput(
            Editor.Text,
            Editor.SelectionStart,
            Editor.SelectionLength,
            e.Text,
            isImeComposing: false,
            out TextEdit edit))
        {
            e.Handled = true;
            ApplyEditorEdit(edit);
        }
    }

    private void Editor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_markdown || Editor.IsReadOnly || !Editor.IsKeyboardFocused || _isImeComposing || e.Key == Key.ImeProcessed)
        {
            return;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys mods = Keyboard.Modifiers;

        // 1. Markdown format shortcuts (Ctrl+... and Ctrl+Shift+..., excluding Alt).
        if (TryMapFormatShortcut(key, mods, out MarkdownFormatCommand command))
        {
            if (MarkdownFormatHandler.TryApply(command, Editor.Text, Editor.SelectionStart, Editor.SelectionLength,
                Environment.NewLine, out TextEdit formatEdit))
            {
                e.Handled = true;
                ApplyEditorEdit(formatEdit);
            }
            return;
        }

        // 2. Enter & Shift+Enter (code fence completion, list/quote continuation, auto-indent).
        if (key == Key.Enter && mods is ModifierKeys.None or ModifierKeys.Shift)
        {
            bool shift = mods == ModifierKeys.Shift;
            if (!shift && MarkdownAutoPairHandler.TryHandleCodeFenceEnter(
                Editor.Text, Editor.SelectionStart, Editor.SelectionLength, Environment.NewLine, out TextEdit fenceEdit))
            {
                e.Handled = true;
                ApplyEditorEdit(fenceEdit);
                return;
            }

            if (MarkdownListHandler.TryHandleEnter(
                Editor.Text, Editor.SelectionStart, Editor.SelectionLength, shift, Environment.NewLine, out TextEdit enterEdit))
            {
                e.Handled = true;
                ApplyEditorEdit(enterEdit);
            }
            return;
        }

        // 3. Tab & Shift+Tab (table cell navigation first, then list hierarchy & 4-space indentation).
        if (key == Key.Tab && mods is ModifierKeys.None or ModifierKeys.Shift)
        {
            e.Handled = true;
            if (MarkdownTableHandler.TryHandleTab(
                Editor.Text, Editor.SelectionStart, Editor.SelectionLength,
                shiftPressed: mods == ModifierKeys.Shift, Environment.NewLine, out TextEdit tableTabEdit))
            {
                ApplyEditorEdit(tableTabEdit);
                return;
            }

            if (MarkdownListHandler.TryHandleTab(
                Editor.Text, Editor.SelectionStart, Editor.SelectionLength,
                shiftPressed: mods == ModifierKeys.Shift, out TextEdit tabEdit))
            {
                ApplyEditorEdit(tabEdit);
            }
            return;
        }

        // 4. Backspace (empty auto-pair deletion, empty list cancellation, ordered list renumbering).
        if (key == Key.Back && mods == ModifierKeys.None)
        {
            if (MarkdownAutoPairHandler.TryHandleBackspace(
                Editor.Text, Editor.SelectionStart, Editor.SelectionLength, out TextEdit pairBackEdit))
            {
                e.Handled = true;
                ApplyEditorEdit(pairBackEdit);
                return;
            }

            if (MarkdownListHandler.TryHandleBackspace(
                Editor.Text, Editor.SelectionStart, Editor.SelectionLength, out TextEdit listBackEdit))
            {
                e.Handled = true;
                ApplyEditorEdit(listBackEdit);
            }
            return;
        }

        // 5. Delete (ordered list renumbering when deleting ordered list items).
        if (key == Key.Delete && mods == ModifierKeys.None)
        {
            if (MarkdownListHandler.TryHandleDelete(
                Editor.Text, Editor.SelectionStart, Editor.SelectionLength, out TextEdit listDelEdit))
            {
                e.Handled = true;
                ApplyEditorEdit(listDelEdit);
            }
            return;
        }

        // 6. Keyboard navigation keys (Home/End/Ctrl+Home/Ctrl+End/PageUp/PageDown) trigger preview sync.
        if (key is Key.Home or Key.End or Key.PageUp or Key.PageDown &&
            mods is ModifierKeys.None or ModifierKeys.Control or ModifierKeys.Shift or (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (SyncScrollEnabled && _showPreview)
            {
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,
                    new Action(() => SyncPreviewFromEditor(force: false)));
            }
        }
    }

    internal static bool TryMapFormatShortcut(Key key, ModifierKeys mods, out MarkdownFormatCommand command)
    {
        command = default;

        if (mods == ModifierKeys.Control)
        {
            switch (key)
            {
                case Key.B:
                    command = MarkdownFormatCommand.Bold;
                    return true;
                case Key.I:
                    command = MarkdownFormatCommand.Italic;
                    return true;
                case Key.K:
                    command = MarkdownFormatCommand.Link;
                    return true;
                case Key.E:
                    command = MarkdownFormatCommand.InlineCode;
                    return true;
                case Key.T:
                    command = MarkdownFormatCommand.Table;
                    return true;
                case Key.M:
                    command = MarkdownFormatCommand.InlineMath;
                    return true;
                case Key.D1 or Key.NumPad1:
                    command = MarkdownFormatCommand.Heading1;
                    return true;
                case Key.D2 or Key.NumPad2:
                    command = MarkdownFormatCommand.Heading2;
                    return true;
                case Key.D3 or Key.NumPad3:
                    command = MarkdownFormatCommand.Heading3;
                    return true;
                case Key.D4 or Key.NumPad4:
                    command = MarkdownFormatCommand.Heading4;
                    return true;
                case Key.D5 or Key.NumPad5:
                    command = MarkdownFormatCommand.Heading5;
                    return true;
                case Key.D6 or Key.NumPad6:
                    command = MarkdownFormatCommand.Heading6;
                    return true;
                case Key.D0 or Key.NumPad0:
                    command = MarkdownFormatCommand.Paragraph;
                    return true;
            }
        }
        else if (mods == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            switch (key)
            {
                case Key.X:
                    command = MarkdownFormatCommand.Strikethrough;
                    return true;
                case Key.K:
                    command = MarkdownFormatCommand.CodeBlock;
                    return true;
                case Key.M:
                    command = MarkdownFormatCommand.DisplayMath;
                    return true;
                case Key.H:
                    command = MarkdownFormatCommand.Highlight;
                    return true;
                case Key.L:
                    command = MarkdownFormatCommand.TaskList;
                    return true;
                case Key.OemPlus:
                    command = MarkdownFormatCommand.Superscript;
                    return true;
                case Key.OemMinus:
                    command = MarkdownFormatCommand.Subscript;
                    return true;
                case Key.D7 or Key.NumPad7:
                    command = MarkdownFormatCommand.OrderedList;
                    return true;
                case Key.D8 or Key.NumPad8:
                    command = MarkdownFormatCommand.UnorderedList;
                    return true;
                case Key.D9 or Key.NumPad9:
                    command = MarkdownFormatCommand.Blockquote;
                    return true;
            }
        }

        return false;
    }

    private void Editor_PreviewPasteCanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste || !_markdown || Editor.IsReadOnly)
        {
            return;
        }

        try
        {
            IDataObject? data = Clipboard.GetDataObject();
            if (data is null || MarkdownImageHelper.HasPlainText(data))
            {
                return;
            }

            if (data.GetDataPresent("PNG") ||
                data.GetDataPresent(DataFormats.Bitmap) ||
                data.GetDataPresent(DataFormats.Dib) ||
                MarkdownImageHelper.ExtractDroppedImageFiles(data, out _, out _))
            {
                e.CanExecute = true;
                e.Handled = true;
            }
        }
        catch (Exception error) when (error is ExternalException or IOException or InvalidOperationException)
        {
        }
    }

    private void Editor_PreviewPasteExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste || !_markdown || Editor.IsReadOnly)
        {
            return;
        }

        IDataObject? data;
        try
        {
            data = Clipboard.GetDataObject();
        }
        catch (Exception error) when (error is ExternalException or IOException or InvalidOperationException)
        {
            return;
        }

        // Plain text paste: check if Excel / TSV tabular text should convert to Markdown table.
        if (data is null)
        {
            return;
        }

        if (MarkdownImageHelper.HasPlainText(data))
        {
            try
            {
                string? clipText = data.GetData(DataFormats.UnicodeText) as string
                    ?? data.GetData(DataFormats.Text) as string;
                if (!string.IsNullOrEmpty(clipText) &&
                    !MarkdownContext.IsInsideFencedCodeBlock(Editor.Text, Editor.SelectionStart) &&
                    MarkdownTableHandler.TryConvertTsvToMarkdownTable(clipText, Environment.NewLine, out string mdTable))
                {
                    e.Handled = true;
                    int selStart = Editor.SelectionStart;
                    string prefix = selStart > 0 && Editor.Text[selStart - 1] is not ('\r' or '\n')
                        ? Environment.NewLine : "";
                    ApplyEditorEdit(new TextEdit(
                        selStart,
                        Editor.SelectionLength,
                        prefix + mdTable,
                        selStart + prefix.Length + mdTable.Length,
                        0), renderPreviewImmediately: true);
                }
            }
            catch (Exception error) when (error is ExternalException or InvalidOperationException)
            {
            }
            return;
        }

        // Case 1: Image bitmap / PNG screenshot / browser copied image.
        if (MarkdownImageHelper.TryExtractClipboardImageBytes(data, out byte[] pngBytes))
        {
            e.Handled = true;
            if (!EnsureSavedForImage())
            {
                return;
            }

            try
            {
                string reference = MarkdownImageHelper.SaveClipboardImageAsMarkdown(_path!, pngBytes);
                ApplyEditorEdit(new TextEdit(
                    Editor.SelectionStart,
                    Editor.SelectionLength,
                    reference,
                    Editor.SelectionStart + reference.Length,
                    0), renderPreviewImmediately: true);
                Editor.Focus();
            }
            catch (Exception error) when (IsFileError(error))
            {
                ShowError("粘贴图片失败", error.Message);
            }
            return;
        }

        // Case 2: Image file(s) copied via Ctrl+C in Windows File Explorer.
        if (MarkdownImageHelper.ExtractDroppedImageFiles(data, out string[] imageFiles, out _))
        {
            e.Handled = true;
            if (!EnsureSavedForImage())
            {
                return;
            }

            try
            {
                string references = MarkdownImageHelper.ImportImagesAsMarkdown(_path!, imageFiles, Environment.NewLine);
                ApplyEditorEdit(new TextEdit(
                    Editor.SelectionStart,
                    Editor.SelectionLength,
                    references,
                    Editor.SelectionStart + references.Length,
                    0), renderPreviewImmediately: true);
                Editor.Focus();
            }
            catch (Exception error) when (IsFileError(error))
            {
                ShowError("粘贴图片失败", error.Message);
            }
        }
    }

    private void Editor_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (!_markdown || Editor.IsReadOnly || !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return;
        }

        if (MarkdownImageHelper.ExtractDroppedImageFiles(e.Data, out _, out _))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;

            int dropIndex = GetEditorDropIndex(e.GetPosition(Editor));
            if (Editor.SelectionStart != dropIndex || Editor.SelectionLength != 0)
            {
                Editor.Select(dropIndex, 0);
            }
            if (!Editor.IsKeyboardFocused && Window.GetWindow(this) is { IsActive: true })
            {
                Editor.Focus();
            }
        }
        else
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }
    }

    private void Editor_PreviewDrop(object sender, DragEventArgs e)
    {
        if (!_markdown || Editor.IsReadOnly || !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return;
        }

        e.Handled = true;
        if (!MarkdownImageHelper.ExtractDroppedImageFiles(e.Data, out string[] imageFiles, out int skipped))
        {
            return;
        }

        int dropIndex = GetEditorDropIndex(e.GetPosition(Editor));
        Editor.Select(dropIndex, 0);
        Editor.Focus();

        if (!EnsureSavedForImage())
        {
            return;
        }

        try
        {
            string references = MarkdownImageHelper.ImportImagesAsMarkdown(_path!, imageFiles, Environment.NewLine);
            ApplyEditorEdit(new TextEdit(
                dropIndex,
                0,
                references,
                dropIndex + references.Length,
                0), renderPreviewImmediately: true);

            if (skipped > 0)
            {
                StatusLabel.Text = $"已插入 {imageFiles.Length} 张图片（忽略 {skipped} 个非图片文件）";
            }
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowError("拖入图片失败", error.Message);
        }
    }

    private int GetEditorDropIndex(Point position)
    {
        if (Editor.Text.Length == 0)
        {
            return 0;
        }

        int index = Editor.GetCharacterIndexFromPoint(position, snapToText: true);
        if (index < 0)
        {
            return Editor.Text.Length;
        }

        if (index < Editor.Text.Length && Editor.Text[index] is not ('\r' or '\n'))
        {
            Rect charRect = Editor.GetRectFromCharacterIndex(index);
            if (!charRect.IsEmpty && position.X > charRect.Left + charRect.Width / 2.0)
            {
                index++;
            }
        }

        return Math.Clamp(index, 0, Editor.Text.Length);
    }

    private void OpenPreviewImage(string imagePath, string alt)
    {
        try
        {
            var viewer = new ImageViewerWindow(imagePath, alt) { Owner = Host };
            viewer.ShowDialog();
        }
        catch (Exception error) when (IsFileError(error) || error is InvalidOperationException)
        {
            ShowError("打开图片失败", error.Message);
        }
    }

    private void TogglePreviewTask(int sourceLineIndex, bool targetChecked)
    {
        if (!_markdown || Editor.IsReadOnly || Note is null)
        {
            return;
        }

        if (MarkdownFormatHandler.TryToggleTaskCheckboxAtLine(
            Editor.Text,
            sourceLineIndex,
            targetChecked,
            out TextEdit edit))
        {
            int savedCaret = Editor.SelectionStart;
            int savedLen = Editor.SelectionLength;
            ApplyEditorEdit(edit with
            {
                NewSelectionStart = Math.Clamp(savedCaret, 0, Editor.Text.Length),
                NewSelectionLength = Math.Clamp(savedLen, 0, Math.Max(0, Editor.Text.Length - savedCaret))
            }, renderPreviewImmediately: true);
        }
    }

    private void ResizePreviewImage(int imageOccurrenceIndex, string rawUrl, int newWidthPx)
    {
        if (!_markdown || Editor.IsReadOnly || Note is null)
        {
            return;
        }

        if (MarkdownImageHelper.TryUpdateImageWidth(
            Editor.Text,
            imageOccurrenceIndex,
            rawUrl,
            newWidthPx,
            Editor.SelectionStart,
            Editor.SelectionLength,
            out TextEdit edit))
        {
            ApplyEditorEdit(edit, renderPreviewImmediately: true);
        }
    }

    internal void ApplyEditorEdit(TextEdit edit, bool renderPreviewImmediately = false)
    {
        if (IsInstantRenderMode && Note is { } note)
        {
            string current = note.Text;
            int s = Math.Clamp(edit.ReplaceStart, 0, current.Length);
            int l = Math.Clamp(edit.ReplaceLength, 0, current.Length - s);
            int prevCaret = GetActiveCaretIndex();

            if (l == 0 && edit.Replacement.Length == 0)
            {
                int nextPos = Math.Clamp(edit.NewSelectionStart, 0, current.Length);
                int nextSel = Math.Clamp(edit.NewSelectionLength, 0, current.Length - nextPos);
                InstantEditor.NavigateToSourceOffset(nextPos, nextSel, focusEditor: true, activateBlock: true);
                return;
            }

            string updated = string.Concat(current.AsSpan(0, s), edit.Replacement, current.AsSpan(s + l));
            int selStart = Math.Clamp(edit.NewSelectionStart, 0, updated.Length);
            int selLen = Math.Clamp(edit.NewSelectionLength, 0, updated.Length - selStart);

            note.SetText(updated, recordEdit: true, caretBefore: prevCaret, caretAfter: selStart, allowCoalesce: false);
            _loading = true;
            try
            {
                Editor.Text = updated;
                Editor.Select(selStart, selLen);
            }
            finally
            {
                _loading = false;
            }

            InstantEditor.SyncFromSource(updated, note.Path, selStart, selLen,
                preserveActiveEditor: false, focusActive: true);
            InstantEditor.NavigateToSourceOffset(selStart, selLen, focusEditor: true, activateBlock: true);

            Host.NotifyNoteChanged(note);
            UpdateCaretStatus();
            RefreshUndoButtons();
            if (OutlineOpen)
            {
                RefreshOutlineOnly();
            }
            return;
        }

        int start = Math.Clamp(edit.ReplaceStart, 0, Editor.Text.Length);
        int length = Math.Clamp(edit.ReplaceLength, 0, Editor.Text.Length - start);

        // Pure caret/selection adjustment: never modify text or pollute Undo history.
        if (length == 0 && edit.Replacement.Length == 0)
        {
            int caretStart = Math.Clamp(edit.NewSelectionStart, 0, Editor.Text.Length);
            int caretLen = Math.Clamp(edit.NewSelectionLength, 0, Editor.Text.Length - caretStart);
            Editor.Select(caretStart, caretLen);
            return;
        }

        Editor.BeginChange();
        try
        {
            Editor.Select(start, length);
            Editor.SelectedText = edit.Replacement;
            int selStart = Math.Clamp(edit.NewSelectionStart, 0, Editor.Text.Length);
            int selLen = Math.Clamp(edit.NewSelectionLength, 0, Editor.Text.Length - selStart);
            Editor.Select(selStart, selLen);
        }
        finally
        {
            Editor.EndChange();
        }

        if (renderPreviewImmediately)
        {
            RenderPreviewNow();
        }
    }

    private void RenderPreviewNow()
    {
        if (_markdown && _showPreview && EditorView.Visibility == Visibility.Visible)
        {
            RenderPreview(null, EventArgs.Empty);
        }
    }
}
