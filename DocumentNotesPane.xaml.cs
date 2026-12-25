using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MyDesk;

public partial class DocumentNotesPane : UserControl
{
    internal event EventHandler? CloseRequested;
    internal event Action<CoursewareReference>? ReferenceSelected;
    internal event Action<int>? PageJumpRequested;
    internal event EventHandler? CiteCurrentPageRequested;

    public DocumentNotesPane()
    {
        InitializeComponent();
    }

    internal void UpdateState(
        DocumentLinkedNotesSnapshot? snapshot,
        int currentPage,
        int? totalPages,
        bool isPaged,
        bool hasOpenNoteInOtherPane,
        bool isLoading,
        SplitPaneSide noteJumpSide = SplitPaneSide.Right)
    {
        CiteButtonText.Text = isPaged
            ? (hasOpenNoteInOtherPane ? $"插入第 {currentPage} 页来源到笔记" : $"复制第 {currentPage} 页来源链接")
            : (hasOpenNoteInOtherPane ? "插入课件来源到笔记" : "复制课件来源链接");

        if (isLoading && snapshot is null)
        {
            PageSummaryText.Text = isPaged
                ? (totalPages is > 0 ? $"第 {currentPage} / {totalPages.Value} 页 · 正在扫描…" : $"第 {currentPage} 页 · 正在扫描…")
                : "正在扫描关联笔记…";
            CurrentEmptyText.Text = "正在查找关联笔记…";
            CurrentEmptyCard.Visibility = Visibility.Visible;
            CurrentPageList.ItemsSource = null;
            OtherSection.Visibility = Visibility.Collapsed;
            return;
        }

        int currentCount = snapshot?.CurrentPageCount ?? 0;
        var otherCombined = new List<CoursewareReference>();
        if (snapshot is not null)
        {
            otherCombined.AddRange(snapshot.OtherPageNotes);
            otherCombined.AddRange(snapshot.DocumentLevelNotes);
        }

        if (isPaged)
        {
            string pageText = totalPages is > 0 ? $"第 {currentPage} / {totalPages.Value} 页" : $"第 {currentPage} 页";
            PageSummaryText.Text = $"{pageText} · 本页 {currentCount} 条，共 {(snapshot?.TotalCount ?? 0)} 条";
            CurrentSectionTitle.Text = $"第 {currentPage} 页关联笔记（{currentCount}）";
            CurrentEmptyText.Text = $"第 {currentPage} 页暂无关联笔记\n点击上方按钮即可在笔记中建立关联";
        }
        else
        {
            int total = snapshot?.TotalCount ?? 0;
            PageSummaryText.Text = $"共关联 {total} 条笔记";
            CurrentSectionTitle.Text = $"关联笔记（{total}）";
            CurrentEmptyText.Text = "本课件暂无关联笔记\n点击上方按钮即可在笔记中建立关联";
        }

        if (isPaged)
        {
            CurrentPageList.ItemsSource = snapshot?.CurrentPageNotes;
            CurrentEmptyCard.Visibility = currentCount == 0 ? Visibility.Visible : Visibility.Collapsed;

            if (otherCombined.Count > 0)
            {
                OtherSectionTitle.Text = $"本课件其他页面关联笔记（{otherCombined.Count}）";
                OtherNotesList.ItemsSource = otherCombined;
                OtherSection.Visibility = Visibility.Visible;
            }
            else
            {
                OtherNotesList.ItemsSource = null;
                OtherSection.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            var all = new List<CoursewareReference>();
            if (snapshot is not null)
            {
                all.AddRange(snapshot.CurrentPageNotes);
                all.AddRange(snapshot.OtherPageNotes);
                all.AddRange(snapshot.DocumentLevelNotes);
            }
            CurrentPageList.ItemsSource = all;
            CurrentEmptyCard.Visibility = all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            OtherNotesList.ItemsSource = null;
            OtherSection.Visibility = Visibility.Collapsed;
        }

        string sideLabel = noteJumpSide == SplitPaneSide.Left ? "左侧" : "右侧";
        FooterStatus.Text = otherCombined.Count > 0 && isPaged
            ? $"点击笔记在{sideLabel}打开并定位 · 点击页码跳转对应页"
            : $"点击笔记可在{sideLabel}打开并定位";
    }

    private void Close_Click(object sender, RoutedEventArgs e) =>
        CloseRequested?.Invoke(this, EventArgs.Empty);

    private void CiteCurrentPage_Click(object sender, RoutedEventArgs e) =>
        CiteCurrentPageRequested?.Invoke(this, EventArgs.Empty);

    private void ReferenceCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: CoursewareReference reference })
        {
            ReferenceSelected?.Invoke(reference);
        }
    }

    private void PageBadge_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: CoursewareReference { PageNumber: { } page } })
        {
            PageJumpRequested?.Invoke(page);
        }
    }

    private void Pane_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}
