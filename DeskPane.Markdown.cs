using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace MyDesk;

public partial class DeskPane
{
    private bool _isImeComposing;
    private long _lastEditorPasteTick;

    private void InitializeMarkdownEditing()
    {
        TextCompositionManager.AddPreviewTextInputStartHandler(Editor, Editor_PreviewTextInputStart);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(Editor, Editor_PreviewTextInputUpdate);
        TextCompositionManager.AddPreviewTextInputHandler(Editor, Editor_PreviewTextInput);
        TextCompositionManager.AddTextInputHandler(Editor, Editor_TextInput);

        CommandManager.AddPreviewCanExecuteHandler(Editor, Editor_PreviewPasteCanExecute);
        CommandManager.AddPreviewExecutedHandler(Editor, Editor_PreviewPasteExecuted);
    }

    private void EditorContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu menu)
        {
            PopulateEditorContextMenu(menu, isInstantMode: false, targetTextBox: Editor, instantBlock: null);
        }
    }

    private void PreviewContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu)
        {
            return;
        }

        menu.Items.Clear();
        bool hasSelection = Preview.Selection is { IsEmpty: false };
        menu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Common_Copy"), "Ctrl+C", () => ApplicationCommands.Copy.Execute(null, Preview), isEnabled: hasSelection));
        menu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Common_SelectAll"), "Ctrl+A", () => ApplicationCommands.SelectAll.Execute(null, Preview)));
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Common_Find"), "Ctrl+F", ShowEditorSearch));
    }

    private void PopulateEditorContextMenu(
        ContextMenu menu,
        bool isInstantMode,
        TextBox? targetTextBox,
        InstantBlockItem? instantBlock)
    {
        menu.Items.Clear();
        bool readOnly = Editor.IsReadOnly;
        bool hasBox = targetTextBox is not null;
        bool hasSelection = hasBox && targetTextBox!.SelectionLength > 0;
        bool canPaste = !readOnly && HasClipboardContentForEditor();

        // 0. If cursor is on a courseware source link, offer quick open at top of context menu.
        if (_markdown)
        {
            int linkProbeOffset = hasBox
                ? (isInstantMode && instantBlock is not null
                    ? instantBlock.StartOffset + targetTextBox!.SelectionStart
                    : Editor.CaretIndex)
                : (instantBlock?.StartOffset ?? GetActiveCaretIndex());
            string probeText = Note?.Text ?? Editor.Text;
            if (CoursewareLinkParser.TryFindLinkAtOffset(probeText, linkProbeOffset, _path, _library.Root,
                    out var linkTarget, out _))
            {
                string openLabel = linkTarget.PageNumber is >= 1
                    ? Loc.Format("Str_Editor_CtxOpenCoursewarePageFormat", linkTarget.FileName, linkTarget.PageNumber.Value)
                    : Loc.Format("Str_Editor_CtxOpenCoursewareFormat", linkTarget.FileName);
                menu.Items.Add(CreateContextMenuItem(
                    openLabel,
                    Loc.Get("Str_Editor_CtxCtrlClick"),
                    () => OnCoursewareLinkClicked(linkTarget)));
                menu.Items.Add(new Separator());
            }
        }

        // 1. Undo / Redo
        menu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Common_Undo"), "Ctrl+Z", () =>
        {
            StepUndo(redo: false);
            FocusEditor();
        }, isEnabled: !readOnly && Note?.CanUndo == true));
        menu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Common_Redo"), "Ctrl+Y", () =>
        {
            StepUndo(redo: true);
            FocusEditor();
        }, isEnabled: !readOnly && Note?.CanRedo == true));

        menu.Items.Add(new Separator());

        // 2. Cut / Copy / Paste / Select All
        menu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Common_Cut"), "Ctrl+X", () => targetTextBox?.Cut(),
            isEnabled: !readOnly && hasSelection));

        bool canCopy = hasSelection || (isInstantMode && (instantBlock is not null || !string.IsNullOrEmpty(Note?.Text)));
        string copyLabel = !hasSelection && isInstantMode && instantBlock is not null
            ? Loc.Get("Str_Editor_CtxCopyBlock")
            : Loc.Get("Str_Common_Copy");
        menu.Items.Add(CreateContextMenuItem(copyLabel, "Ctrl+C", () =>
        {
            if (hasSelection && targetTextBox is not null)
            {
                targetTextBox.Copy();
            }
            else if (isInstantMode)
            {
                string raw = instantBlock?.EditText ?? Note?.Text ?? "";
                if (raw.Length > 0)
                {
                    try
                    {
                        Clipboard.SetText(raw);
                        ShowTransientStatus(Loc.Get("Str_Editor_CopiedMarkdown"));
                    }
                    catch (ExternalException)
                    {
                    }
                }
            }
        }, isEnabled: canCopy));

        menu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Common_Paste"), "Ctrl+V", () =>
        {
            if (isInstantMode)
            {
                int? fallbackOffset = instantBlock is not null ? instantBlock.EndOffset : (int?)null;
                InstantEditor.PasteFromClipboard(fallbackOffset);
            }
            else
            {
                ApplicationCommands.Paste.Execute(null, Editor);
            }
        }, isEnabled: canPaste));

        menu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Common_SelectAll"), "Ctrl+A", () =>
        {
            if (targetTextBox is not null)
            {
                targetTextBox.Focus();
                targetTextBox.SelectAll();
            }
            else if (isInstantMode && instantBlock is not null)
            {
                InstantEditor.NavigateToSourceOffset(instantBlock.StartOffset, instantBlock.EditText.Length,
                    focusEditor: true, activateBlock: true, scrollIntoView: false);
            }
        }, isEnabled: targetTextBox is not null || (isInstantMode && instantBlock is not null)));

        // 3. Markdown Format / Paragraph / Insert / Table submenus
        if (_markdown && !readOnly)
        {
            int contextCaret = hasBox
                ? (isInstantMode && instantBlock is not null
                    ? instantBlock.StartOffset + targetTextBox!.SelectionStart
                    : Editor.CaretIndex)
                : (instantBlock?.StartOffset ?? GetActiveCaretIndex());
            int contextSelStart = hasBox
                ? (isInstantMode && instantBlock is not null
                    ? instantBlock.StartOffset + targetTextBox!.SelectionStart
                    : Editor.SelectionStart)
                : contextCaret;
            int contextSelLen = hasBox ? targetTextBox!.SelectionLength : 0;

            void ApplyFormatAtContext(MarkdownFormatCommand command)
            {
                string text = Note?.Text ?? Editor.Text;
                if (MarkdownFormatHandler.TryApply(command, text, contextSelStart, contextSelLen, Environment.NewLine, out TextEdit edit))
                {
                    ApplyEditorEdit(edit, renderPreviewImmediately: true);
                    FocusEditor();
                }
            }

            menu.Items.Add(new Separator());

            var formatMenu = new MenuItem { Header = Loc.Get("Str_Editor_CtxFormat") };
            formatMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_CtxBold"), "Ctrl+B", () => ApplyFormatAtContext(MarkdownFormatCommand.Bold)));
            formatMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_CtxItalic"), "Ctrl+I", () => ApplyFormatAtContext(MarkdownFormatCommand.Italic)));
            formatMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_CtxStrike"), "Ctrl+Shift+X", () => ApplyFormatAtContext(MarkdownFormatCommand.Strikethrough)));
            formatMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_CtxInlineCode"), "Ctrl+E", () => ApplyFormatAtContext(MarkdownFormatCommand.InlineCode)));
            formatMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_CtxHighlight"), "Ctrl+Shift+H", () => ApplyFormatAtContext(MarkdownFormatCommand.Highlight)));
            formatMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_CtxSuperscript"), "Ctrl+Shift+=", () => ApplyFormatAtContext(MarkdownFormatCommand.Superscript)));
            formatMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_CtxSubscript"), "Ctrl+Shift+-", () => ApplyFormatAtContext(MarkdownFormatCommand.Subscript)));
            formatMenu.Items.Add(new Separator());
            formatMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_CtxInlineMath"), "Ctrl+M", () => ApplyFormatAtContext(MarkdownFormatCommand.InlineMath)));
            formatMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_InsertLink"), "Ctrl+K", () => ApplyFormatAtContext(MarkdownFormatCommand.Link)));
            formatMenu.Items.Add(new Separator());
            formatMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_CtxClearFormat"), "Ctrl+0", () => ApplyFormatAtContext(MarkdownFormatCommand.Paragraph)));
            menu.Items.Add(formatMenu);

            var blockMenu = new MenuItem { Header = Loc.Get("Str_Editor_CtxParagraph") };
            blockMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_CtxH1"), "Ctrl+1", () => ApplyFormatAtContext(MarkdownFormatCommand.Heading1)));
            blockMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_CtxH2"), "Ctrl+2", () => ApplyFormatAtContext(MarkdownFormatCommand.Heading2)));
            blockMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_CtxH3"), "Ctrl+3", () => ApplyFormatAtContext(MarkdownFormatCommand.Heading3)));
            blockMenu.Items.Add(new Separator());
            blockMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_CtxUnorderedList"), "Ctrl+Shift+8", () => ApplyFormatAtContext(MarkdownFormatCommand.UnorderedList)));
            blockMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_CtxOrderedList"), "Ctrl+Shift+7", () => ApplyFormatAtContext(MarkdownFormatCommand.OrderedList)));
            blockMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_CtxTaskList"), "Ctrl+Shift+L", () => ApplyFormatAtContext(MarkdownFormatCommand.TaskList)));
            blockMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_CtxBlockquote"), "Ctrl+Shift+9", () => ApplyFormatAtContext(MarkdownFormatCommand.Blockquote)));
            blockMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_InsertCodeBlock"), "Ctrl+Shift+K", () => ApplyFormatAtContext(MarkdownFormatCommand.CodeBlock)));
            menu.Items.Add(blockMenu);

            var insertMenu = new MenuItem { Header = Loc.Get("Str_Common_Insert") };
            insertMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_InsertCoursewareLinkEllipsis"), "Ctrl+Alt+L", OpenInsertCoursewareLinkDialog));
            insertMenu.Items.Add(new Separator());
            insertMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_InsertImageEllipsis"), null, () => InsertImage_Click(this, new RoutedEventArgs())));
            insertMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_InsertSketchEllipsis"), null, () => Draw_Click(this, new RoutedEventArgs())));
            insertMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_InsertTableEllipsis"), "Ctrl+T", () => InsertTableMenu_Click(this, new RoutedEventArgs())));
            insertMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_CtxDisplayMath"), "Ctrl+Shift+M", () => ApplyFormatAtContext(MarkdownFormatCommand.DisplayMath)));
            insertMenu.Items.Add(new Separator());
            insertMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_InsertTocMenu"), null, () => ApplyFormatAtContext(MarkdownFormatCommand.Toc)));
            insertMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_InsertFootnoteMenu"), null, () => ApplyFormatAtContext(MarkdownFormatCommand.Footnote)));
            var calloutMenu = new MenuItem { Header = Loc.Get("Str_Editor_CtxCallout") };
            calloutMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_CtxCalloutNote"), null, () => ApplyFormatAtContext(MarkdownFormatCommand.CalloutNote)));
            calloutMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_CtxCalloutWarning"), null, () => ApplyFormatAtContext(MarkdownFormatCommand.CalloutWarning)));
            calloutMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_CtxCalloutInfo"), null, () => ApplyFormatAtContext(MarkdownFormatCommand.CalloutInfo)));
            insertMenu.Items.Add(calloutMenu);
            insertMenu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Editor_InsertHr"), null, () => InsertHorizontalRuleMenu_Click(this, new RoutedEventArgs())));
            menu.Items.Add(insertMenu);

            string currentDocText = Note?.Text ?? Editor.Text;
            if (MarkdownTableHandler.TryGetTableContext(currentDocText, contextCaret, out var tableCtx))
            {
                var tableMenu = new MenuItem { Header = Loc.Get("Str_Editor_CtxTable") };
                tableMenu.Items.Add(CreateTableMenuItem(Loc.Get("Str_Editor_CtxInsertRowAbove"), () => ApplyTableEdit((out TextEdit t) => MarkdownTableHandler.TryInsertRow(currentDocText, contextCaret, below: false, Environment.NewLine, out t))));
                tableMenu.Items.Add(CreateTableMenuItem(Loc.Get("Str_Editor_CtxInsertRowBelow"), () => ApplyTableEdit((out TextEdit t) => MarkdownTableHandler.TryInsertRow(currentDocText, contextCaret, below: true, Environment.NewLine, out t))));
                var delRow = CreateTableMenuItem(Loc.Get("Str_Editor_CtxDeleteRow"), () => ApplyTableEdit((out TextEdit t) => MarkdownTableHandler.TryDeleteRow(currentDocText, contextCaret, Environment.NewLine, out t)));
                delRow.IsEnabled = tableCtx.CurrentRow >= 2;
                tableMenu.Items.Add(delRow);

                tableMenu.Items.Add(new Separator());
                tableMenu.Items.Add(CreateTableMenuItem(Loc.Get("Str_Editor_CtxInsertColLeft"), () => ApplyTableEdit((out TextEdit t) => MarkdownTableHandler.TryInsertColumn(currentDocText, contextCaret, right: false, Environment.NewLine, out t))));
                tableMenu.Items.Add(CreateTableMenuItem(Loc.Get("Str_Editor_CtxInsertColRight"), () => ApplyTableEdit((out TextEdit t) => MarkdownTableHandler.TryInsertColumn(currentDocText, contextCaret, right: true, Environment.NewLine, out t))));
                var delCol = CreateTableMenuItem(Loc.Get("Str_Editor_CtxDeleteCol"), () => ApplyTableEdit((out TextEdit t) => MarkdownTableHandler.TryDeleteColumn(currentDocText, contextCaret, Environment.NewLine, out t)));
                delCol.IsEnabled = tableCtx.ColumnCount > 1;
                tableMenu.Items.Add(delCol);

                tableMenu.Items.Add(new Separator());
                var alignMenu = new MenuItem { Header = Loc.Get("Str_Editor_CtxColAlign") };
                alignMenu.Items.Add(CreateTableMenuItem(Loc.Get("Str_Editor_CtxAlignLeft"), () => ApplyTableEdit((out TextEdit t) => MarkdownTableHandler.TrySetColumnAlignment(currentDocText, contextCaret, TableAlignment.Left, Environment.NewLine, out t))));
                alignMenu.Items.Add(CreateTableMenuItem(Loc.Get("Str_Editor_CtxAlignCenter"), () => ApplyTableEdit((out TextEdit t) => MarkdownTableHandler.TrySetColumnAlignment(currentDocText, contextCaret, TableAlignment.Center, Environment.NewLine, out t))));
                alignMenu.Items.Add(CreateTableMenuItem(Loc.Get("Str_Editor_CtxAlignRight"), () => ApplyTableEdit((out TextEdit t) => MarkdownTableHandler.TrySetColumnAlignment(currentDocText, contextCaret, TableAlignment.Right, Environment.NewLine, out t))));
                tableMenu.Items.Add(alignMenu);

                tableMenu.Items.Add(new Separator());
                tableMenu.Items.Add(CreateTableMenuItem(Loc.Get("Str_Editor_CtxCopyTable"), () =>
                {
                    if (MarkdownTableHandler.TryExtractTableMarkdown(currentDocText, contextCaret, out string md))
                    {
                        try
                        {
                            Clipboard.SetText(md);
                            ShowTransientStatus(Loc.Get("Str_Editor_CopiedTable"));
                        }
                        catch (ExternalException)
                        {
                        }
                    }
                }));

                menu.Items.Add(tableMenu);
            }
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(CreateContextMenuItem(Loc.Get("Str_Common_Find"), "Ctrl+F", ShowEditorSearch));
    }

    private static bool HasClipboardContentForEditor()
    {
        try
        {
            IDataObject? data = Clipboard.GetDataObject();
            if (data is null)
            {
                return false;
            }

            return MarkdownImageHelper.HasPlainText(data) ||
                   data.GetDataPresent("PNG") ||
                   data.GetDataPresent(DataFormats.Bitmap) ||
                   data.GetDataPresent(DataFormats.Dib) ||
                   MarkdownImageHelper.ExtractDroppedImageFiles(data, out _, out _);
        }
        catch (Exception error) when (error is ExternalException or IOException or InvalidOperationException)
        {
            return false;
        }
    }

    private static MenuItem CreateContextMenuItem(string header, string? gesture, Action action, bool isEnabled = true)
    {
        var item = new MenuItem
        {
            Header = header,
            IsEnabled = isEnabled
        };
        if (!string.IsNullOrEmpty(gesture))
        {
            item.InputGestureText = gesture;
        }
        item.Click += (_, _) => action();
        return item;
    }

    private delegate bool TableEditFactory(out TextEdit edit);

    private void ApplyTableEdit(TableEditFactory factory)
    {
        if (factory(out TextEdit edit))
        {
            ApplyEditorEdit(edit, renderPreviewImmediately: true);
            FocusEditor();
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
        bool wasComposing = _isImeComposing;
        _isImeComposing = false;
        if (wasComposing)
        {
            CommitSourceEditorText();
        }
    }

    private void Editor_PreviewTextInputStart(object sender, TextCompositionEventArgs e)
    {
        if (e.TextComposition is { } comp &&
            (comp.GetType().Name.Contains("InputMethod", StringComparison.Ordinal) ||
             !string.IsNullOrEmpty(comp.CompositionText)))
        {
            _isImeComposing = true;
        }
    }

    private void Editor_PreviewTextInputUpdate(object sender, TextCompositionEventArgs e)
    {
        bool stillComposing = !string.IsNullOrEmpty(e.TextComposition?.CompositionText);
        bool wasComposing = _isImeComposing;
        _isImeComposing = stillComposing;
        if (wasComposing && !stillComposing)
        {
            ScheduleCommitSourceEditorIme();
        }
    }

    private void Editor_TextInput(object sender, TextCompositionEventArgs e)
    {
        bool wasComposing = _isImeComposing;
        _isImeComposing = false;
        if (wasComposing)
        {
            ScheduleCommitSourceEditorIme();
        }
    }

    private void ScheduleCommitSourceEditorIme()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!_isImeComposing)
            {
                CommitSourceEditorText();
            }
        }));
    }

    private void Editor_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        bool wasComposing = _isImeComposing;
        _isImeComposing = false;

        if (!_markdown || Editor.IsReadOnly || !Editor.IsKeyboardFocused)
        {
            if (wasComposing)
            {
                ScheduleCommitSourceEditorIme();
            }
            return;
        }

        bool isMatchedPair = MarkdownAutoPairHandler.IsMatchedPairText(e.Text);
        if (wasComposing)
        {
            CommitSourceEditorText();
            // If IME just finished committing a multi-character CJK word (not a paired symbol), pass straight through.
            if (e.Text.Length != 1 && !isMatchedPair)
            {
                ScheduleCommitSourceEditorIme();
                return;
            }
        }

        if (MarkdownTableHandler.TryHandlePipeInput(
            Editor.Text,
            Editor.SelectionStart,
            Editor.SelectionLength,
            e.Text,
            out TextEdit pipeEdit))
        {
            e.Handled = true;
            ApplyEditorEdit(pipeEdit);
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
            return;
        }

        if (wasComposing)
        {
            ScheduleCommitSourceEditorIme();
        }
    }

    internal static Key ResolveEffectiveKey(KeyEventArgs e)
    {
        if (e.Key == Key.ImeProcessed)
        {
            return e.ImeProcessedKey;
        }
        return e.Key == Key.System ? e.SystemKey : e.Key;
    }

    private void Editor_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_markdown || Keyboard.Modifiers != ModifierKeys.Control)
        {
            return;
        }

        int charIndex = Editor.GetCharacterIndexFromPoint(e.GetPosition(Editor), snapToText: false);
        if (charIndex < 0)
        {
            return;
        }

        if (CoursewareLinkParser.TryFindLinkAtOffset(Editor.Text, charIndex, _path, _library.Root, out var target, out _))
        {
            e.Handled = true;
            OnCoursewareLinkClicked(target);
        }
    }

    private void Editor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        ModifierKeys mods = Keyboard.Modifiers;
        bool hasCtrl = mods.HasFlag(ModifierKeys.Control);
        bool isImeControlKey = e.Key == Key.ImeProcessed &&
            !_isImeComposing &&
            e.ImeProcessedKey is Key.Enter or Key.Tab or Key.Back or Key.Delete;
        if (!_markdown || Editor.IsReadOnly || !Editor.IsKeyboardFocused ||
            (e.Key == Key.ImeProcessed && !hasCtrl && !isImeControlKey))
        {
            return;
        }

        if (_isImeComposing)
        {
            if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt)
            {
                return;
            }
            _isImeComposing = false;
            CommitSourceEditorText();
        }

        Key key = ResolveEffectiveKey(e);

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
                case Key.OemPlus or Key.Add:
                    command = MarkdownFormatCommand.Superscript;
                    return true;
                case Key.OemMinus or Key.Subtract:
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

        _lastEditorPasteTick = Environment.TickCount64;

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
                ShowError(Loc.Get("Str_Editor_PasteImageFailedTitle"), error.Message);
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
                ShowError(Loc.Get("Str_Editor_PasteImageFailedTitle"), error.Message);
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
                StatusLabel.Text = Loc.Format("Str_Editor_DroppedImagesNoticeFormat", imageFiles.Length, skipped);
            }
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowError(Loc.Get("Str_Editor_DropImageFailedTitle"), error.Message);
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
            ShowError(Loc.Get("Str_Editor_OpenImageFailedTitle"), error.Message);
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
            }, renderPreviewImmediately: true, activateBlockInInstantMode: false);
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
            ApplyEditorEdit(edit, renderPreviewImmediately: true, activateBlockInInstantMode: false);
        }
    }

    private void DeletePreviewImage(int imageOccurrenceIndex, string rawUrl)
    {
        if (!_markdown || Editor.IsReadOnly || Note is null)
        {
            return;
        }

        string text = Note.Text;
        if (MarkdownImageHelper.TryRemoveImage(
            text,
            imageOccurrenceIndex,
            rawUrl,
            GetActiveSelectionStart(),
            GetActiveSelectionLength(),
            out TextEdit edit))
        {
            ApplyEditorEdit(edit, renderPreviewImmediately: true, activateBlockInInstantMode: false);
            ShowTransientStatus(Loc.Get("Str_Editor_DeletedImageNotice"));
        }
    }

    internal void ApplyEditorEdit(TextEdit edit, bool renderPreviewImmediately = false, bool activateBlockInInstantMode = true)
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
                if (!activateBlockInInstantMode || !InstantEditor.TryApplySelectionInPlace(nextPos, nextSel))
                {
                    InstantEditor.NavigateToSourceOffset(nextPos, nextSel, focusEditor: activateBlockInInstantMode, activateBlock: activateBlockInInstantMode);
                }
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

            bool appliedInPlace = activateBlockInInstantMode &&
                InstantEditor.TryApplyEditInPlace(updated, s, l, edit.Replacement, selStart, selLen);
            if (!appliedInPlace)
            {
                InstantEditor.SyncFromSource(updated, note.Path, selStart, selLen,
                    preserveActiveEditor: false, focusActive: activateBlockInInstantMode, scrollIntoView: activateBlockInInstantMode);
            }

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

        int expectedLength = Editor.Text.Length - length + edit.Replacement.Length;
        int targetSelStart = Math.Clamp(edit.NewSelectionStart, 0, Math.Max(0, expectedLength));
        int targetSelLen = Math.Clamp(edit.NewSelectionLength, 0, Math.Max(0, expectedLength - targetSelStart));

        Editor.BeginChange();
        try
        {
            Editor.Select(start, length);
            Editor.SelectedText = edit.Replacement;
            Editor.Select(targetSelStart, targetSelLen);
        }
        finally
        {
            Editor.EndChange();
        }

        int finalStart = Math.Clamp(edit.NewSelectionStart, 0, Editor.Text.Length);
        int finalLen = Math.Clamp(edit.NewSelectionLength, 0, Editor.Text.Length - finalStart);
        if (Editor.SelectionStart != finalStart || Editor.SelectionLength != finalLen)
        {
            Editor.Select(finalStart, finalLen);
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
