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
            ? (hasOpenNoteInOtherPane
                ? Loc.Format("Str_DocNotes_InsertPageToNoteFormat", currentPage)
                : Loc.Format("Str_DocNotes_CopyPageLinkFormat", currentPage))
            : (hasOpenNoteInOtherPane
                ? Loc.Get("Str_DocNotes_InsertDocToNote")
                : Loc.Get("Str_DocNotes_CopyDocLink"));

        if (isLoading && snapshot is null)
        {
            PageSummaryText.Text = isPaged
                ? (totalPages is > 0
                    ? Loc.Format("Str_DocNotes_ScanningSummaryPageTotalFormat", currentPage, totalPages.Value)
                    : Loc.Format("Str_DocNotes_ScanningSummaryPageFormat", currentPage))
                : Loc.Get("Str_DocNotes_ScanningSummaryDoc");
            CurrentEmptyText.Text = Loc.Get("Str_DocNotes_ScanningEmpty");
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
            int total = snapshot?.TotalCount ?? 0;
            PageSummaryText.Text = totalPages is > 0
                ? Loc.Format("Str_DocNotes_SummaryPageTotalFormat", currentPage, totalPages.Value, currentCount, total)
                : Loc.Format("Str_DocNotes_SummaryPageFormat", currentPage, currentCount, total);
            CurrentSectionTitle.Text = Loc.Format("Str_DocNotes_CurrentSectionFormat", currentPage, currentCount);
            CurrentEmptyText.Text = Loc.Format("Str_DocNotes_EmptyCurrentPageFormat", currentPage);
        }
        else
        {
            int total = snapshot?.TotalCount ?? 0;
            PageSummaryText.Text = Loc.Format("Str_DocNotes_SummaryDocFormat", total);
            CurrentSectionTitle.Text = Loc.Format("Str_DocNotes_AllSectionFormat", total);
            CurrentEmptyText.Text = Loc.Get("Str_DocNotes_EmptyDoc");
        }

        if (isPaged)
        {
            CurrentPageList.ItemsSource = null;
            CurrentPageList.ItemsSource = snapshot?.CurrentPageNotes;
            CurrentEmptyCard.Visibility = currentCount == 0 ? Visibility.Visible : Visibility.Collapsed;

            if (otherCombined.Count > 0)
            {
                OtherSectionTitle.Text = Loc.Format("Str_DocNotes_OtherSectionFormat", otherCombined.Count);
                OtherNotesList.ItemsSource = null;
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
            CurrentPageList.ItemsSource = null;
            CurrentPageList.ItemsSource = all;
            CurrentEmptyCard.Visibility = all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            OtherNotesList.ItemsSource = null;
            OtherSection.Visibility = Visibility.Collapsed;
        }

        string sideLabel = noteJumpSide == SplitPaneSide.Left
            ? Loc.Get("Str_Common_LeftSide")
            : Loc.Get("Str_Common_RightSide");
        FooterStatus.Text = otherCombined.Count > 0 && isPaged
            ? Loc.Format("Str_DocNotes_FooterBothFormat", sideLabel)
            : Loc.Format("Str_DocNotes_FooterSingleFormat", sideLabel);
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
