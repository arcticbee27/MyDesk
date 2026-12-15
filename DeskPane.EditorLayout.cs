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
        nameof(SyncScrollEnabled), typeof(bool), typeof(DeskPane), new PropertyMetadata(true));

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
    private bool _overflowSyncScroll;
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
        bool previewVisible = md && _showPreview;
        double available = EditorToolbar.ActualWidth;
        if (available <= 0)
        {
            available = 900;
        }

        // Core always-visible buttons: Back, Save, Search, More (+ Settings if visible), plus min title width (~110px).
        const double buttonSlot = 41.0;
        double fixedWidth = 28 + 110 + (4 * buttonSlot) + (SettingsButtonVisibility == Visibility.Visible ? buttonSlot : 0);

        // Optional buttons in priority order (first to hide when width is tight -> last to hide).
        bool wantOutline = md;
        bool wantSplit = true;
        bool wantUndoRedo = true;
        bool wantPreview = md;
        bool wantSync = previewVisible;
        bool wantInsert = true;

        int optionalSlots =
            (wantOutline ? 1 : 0) +
            (wantSplit ? 1 : 0) +
            (wantUndoRedo ? 2 : 0) +
            (wantPreview ? 1 : 0) +
            (wantSync ? 1 : 0) +
            (wantInsert ? 1 : 0);

        double needed = fixedWidth + optionalSlots * buttonSlot;

        _overflowInsert = false;
        _overflowSyncScroll = false;
        _overflowPreview = false;
        _overflowUndoRedo = false;
        _overflowSplit = false;
        _overflowOutline = false;

        if (needed > available && wantInsert)
        {
            _overflowInsert = true;
            needed -= buttonSlot;
        }
        if (needed > available && wantSync)
        {
            _overflowSyncScroll = true;
            needed -= buttonSlot;
        }
        if (needed > available && wantPreview)
        {
            _overflowPreview = true;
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

        OutlineToggleButton.Visibility = wantOutline && !_overflowOutline ? Visibility.Visible : Visibility.Collapsed;
        UndoButton.Visibility = wantUndoRedo && !_overflowUndoRedo ? Visibility.Visible : Visibility.Collapsed;
        RedoButton.Visibility = wantUndoRedo && !_overflowUndoRedo ? Visibility.Visible : Visibility.Collapsed;
        InsertMenuButton.Visibility = wantInsert && !_overflowInsert ? Visibility.Visible : Visibility.Collapsed;
        SyncScrollButton.Visibility = wantSync && !_overflowSyncScroll ? Visibility.Visible : Visibility.Collapsed;
        PreviewToggleButton.Visibility = wantPreview && !_overflowPreview ? Visibility.Visible : Visibility.Collapsed;
        EditorSplitButton.Visibility = wantSplit && !_overflowSplit ? Visibility.Visible : Visibility.Collapsed;

        // Update tooltips to reflect live toggle states.
        PreviewToggleButton.ToolTip = previewVisible ? "隐藏预览" : "显示预览";
        SyncScrollButton.ToolTip = SyncScrollEnabled ? "同步滚动（已开启）" : "同步滚动（已关闭）";
        EditorSplitButton.ToolTip = IsSplitMode ? "取消分屏" : "分屏";
        OutlineToggleButton.ToolTip = OutlineOpen ? "收起大纲（Ctrl+Shift+O）" : "展开大纲（Ctrl+Shift+O）";
    }

    private void InsertContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        Visibility mdVis = _markdown ? Visibility.Visible : Visibility.Collapsed;
        InsertMarkdownSeparator.Visibility = mdVis;
        InsertCodeMenuItem.Visibility = mdVis;
        InsertTableMenuItem.Visibility = mdVis;
        InsertLinkMenuItem.Visibility = mdVis;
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
            OverflowInsertTableItem.Visibility = mdVis;
            OverflowInsertLinkItem.Visibility = mdVis;
            OverflowInsertHrItem.Visibility = mdVis;
            hasAnyOverflow = true;
        }

        OverflowSyncScrollItem.Visibility = previewVisible && _overflowSyncScroll ? Visibility.Visible : Visibility.Collapsed;
        if (previewVisible && _overflowSyncScroll)
        {
            OverflowSyncScrollItem.IsChecked = SyncScrollEnabled;
            hasAnyOverflow = true;
        }

        OverflowPreviewItem.Visibility = md && _overflowPreview ? Visibility.Visible : Visibility.Collapsed;
        if (md && _overflowPreview)
        {
            OverflowPreviewItem.Header = previewVisible ? "隐藏预览" : "显示预览";
            OverflowPreviewItem.IsChecked = previewVisible;
            hasAnyOverflow = true;
        }

        OverflowSplitItem.Visibility = _overflowSplit ? Visibility.Visible : Visibility.Collapsed;
        if (_overflowSplit)
        {
            OverflowSplitItem.Header = IsSplitMode ? "取消分屏" : "分屏";
            OverflowSplitItem.IsChecked = IsSplitMode;
            hasAnyOverflow = true;
        }

        OverflowSeparator.Visibility = hasAnyOverflow ? Visibility.Visible : Visibility.Collapsed;

        bool hasFile = !string.IsNullOrWhiteSpace(_path) && File.Exists(_path);
        CopyPathMenuItem.IsEnabled = !string.IsNullOrWhiteSpace(_path);
        RevealInExplorerMenuItem.IsEnabled = hasFile;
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

        var edit = MarkdownFormatHandler.InsertTableWithSize(
            Editor.Text,
            Editor.SelectionStart,
            Editor.SelectionLength,
            dialog.RowCount,
            dialog.ColumnCount,
            Environment.NewLine);
        ApplyEditorEdit(edit);
    }

    private void InsertLinkMenu_Click(object sender, RoutedEventArgs e)
    {
        if (!_markdown || Editor.IsReadOnly)
        {
            return;
        }

        if (MarkdownFormatHandler.TryApply(MarkdownFormatCommand.Link, Editor.Text,
            Editor.SelectionStart, Editor.SelectionLength, Environment.NewLine, out TextEdit edit))
        {
            ApplyEditorEdit(edit);
            FocusEditor();
        }
    }

    private void InsertHorizontalRuleMenu_Click(object sender, RoutedEventArgs e)
    {
        if (!_markdown || Editor.IsReadOnly)
        {
            return;
        }

        var edit = MarkdownFormatHandler.InsertHorizontalRule(
            Editor.Text, Editor.SelectionStart, Editor.SelectionLength, Environment.NewLine);
        ApplyEditorEdit(edit);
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
            StatusLabel.Text = "已复制文件路径";
        }
        catch (ExternalException error)
        {
            ShowError("复制路径失败", error.Message);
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
            ShowError("打开位置失败", error.Message);
        }
    }

    private void WordCount_Click(object sender, RoutedEventArgs e)
    {
        string name = _path is null ? $"未命名.{(_markdown ? "md" : "txt")}" : Path.GetFileName(_path);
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
        string text = Editor.Text;
        int caret = Math.Clamp(Editor.CaretIndex, 0, text.Length);
        (int line, int column) = ComputeLineColumn(text, caret);
        CaretPositionLabel.Text = $"行 {line}, 列 {column}";

        int selLen = Editor.SelectionLength;
        if (selLen > 0)
        {
            int selRunes = text.AsSpan(Editor.SelectionStart, Math.Min(selLen, text.Length - Editor.SelectionStart))
                .ToString().EnumerateRunes().Count();
            SelectionCountLabel.Text = $"已选 {selRunes:N0} 字";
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
        if (EditorStatusBar is null || FormatLabel is null)
        {
            return;
        }

        double width = EditorStatusBar.ActualWidth;
        if (width <= 0)
        {
            return;
        }

        bool showFormat = width >= 430;
        bool showTotal = width >= 350;
        bool showCaret = width >= 260;

        FormatSep.Visibility = FormatLabel.Visibility = showFormat ? Visibility.Visible : Visibility.Collapsed;
        TotalCountSep.Visibility = CountLabel.Visibility = showTotal ? Visibility.Visible : Visibility.Collapsed;
        CaretPositionLabel.Visibility = showCaret ? Visibility.Visible : Visibility.Collapsed;

        // Keep selection count visible whenever text is selected and space allows.
        bool hasSelection = Editor.SelectionLength > 0 && width >= 300;
        SelectionCountLabel.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
        SelectionCountSep.Visibility = hasSelection && showCaret ? Visibility.Visible : Visibility.Collapsed;
        if (!showCaret && !hasSelection)
        {
            TotalCountSep.Visibility = Visibility.Collapsed;
        }
    }
}
