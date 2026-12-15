using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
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

        // 3. Tab & Shift+Tab (list hierarchy & single/multi-line 4-space indentation).
        if (key == Key.Tab && mods is ModifierKeys.None or ModifierKeys.Shift)
        {
            e.Handled = true;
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

        // Requirement 4.1.6: Keep native text paste behavior when clipboard contains plain text.
        if (data is null || MarkdownImageHelper.HasPlainText(data))
        {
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
