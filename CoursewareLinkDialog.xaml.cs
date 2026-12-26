using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MyDesk;

public partial class CoursewareLinkDialog : Window
{
    private sealed record CoursewareChoiceItem(
        string Path,
        string Name,
        string Location,
        string TypeLabel,
        string StatusTag,
        int Priority,
        int? OpenPage)
    {
        public bool HasStatusTag => !string.IsNullOrEmpty(StatusTag);
    }

    private readonly DocumentTextCache _textCache;
    private readonly List<CoursewareChoiceItem> _allItems;
    private bool _suppressLabelSync;
    private bool _userCustomizedLabel;

    public string? SelectedDocumentPath { get; private set; }
    public int? SelectedPage { get; private set; }
    public string SelectedLabel { get; private set; } = string.Empty;

    internal CoursewareLinkDialog(
        MainWindow owner,
        string? currentNotePath,
        (string Path, int? Page)? openCourseware)
    {
        Owner = owner;
        _textCache = owner.DocumentText;
        InitializeComponent();

        _allItems = BuildCoursewareChoices(owner.Library, currentNotePath, openCourseware);
        ApplyFilter();

        Loaded += (_, _) =>
        {
            if (CoursewareList.SelectedItem is CoursewareChoiceItem selected && selected.OpenPage is >= 1)
            {
                PageInput.Focus();
                PageInput.SelectAll();
            }
            else if (_allItems.Count > 0)
            {
                FilterInput.Focus();
            }
        };
    }

    private static List<CoursewareChoiceItem> BuildCoursewareChoices(
        NoteLibrary library,
        string? currentNotePath,
        (string Path, int? Page)? openCourseware)
    {
        string? noteFolder = string.IsNullOrWhiteSpace(currentNotePath) ? null : Path.GetDirectoryName(currentNotePath);
        string? noteSubject = GetSubjectFolder(library.Root, noteFolder);

        var items = new List<CoursewareChoiceItem>();
        foreach (var entry in CoursewareLinkParser.EnumerateLibraryCoursewareFiles(library))
        {
            string? docFolder = Path.GetDirectoryName(entry.Path);
            string location = docFolder is null
                ? Loc.Get("Str_Library_Unfiled")
                : LibrarySearch.FolderLabel(library, docFolder);

            bool isOpen = openCourseware is { } open && NoteLibrary.SamePath(open.Path, entry.Path);
            int? openPage = isOpen ? openCourseware!.Value.Page : null;

            int priority;
            string statusTag = "";
            if (isOpen)
            {
                priority = 0;
                statusTag = openPage is >= 1
                    ? Loc.Format("Str_Courseware_TagOpenPageFormat", openPage.Value)
                    : Loc.Get("Str_Courseware_TagOpen");
            }
            else if (noteFolder is not null && docFolder is not null && NoteLibrary.SamePath(noteFolder, docFolder))
            {
                priority = 1;
                statusTag = Loc.Get("Str_Courseware_TagSameFolder");
            }
            else if (noteSubject is not null && docFolder is not null &&
                     string.Equals(noteSubject, GetSubjectFolder(library.Root, docFolder), StringComparison.OrdinalIgnoreCase))
            {
                priority = 2;
            }
            else
            {
                priority = 3;
            }

            items.Add(new CoursewareChoiceItem(
                entry.Path,
                entry.Name,
                location,
                entry.TypeLabel,
                statusTag,
                priority,
                openPage));
        }

        items.Sort((a, b) =>
        {
            int cmp = a.Priority.CompareTo(b.Priority);
            if (cmp != 0) return cmp;
            cmp = StringComparer.CurrentCultureIgnoreCase.Compare(a.Location, b.Location);
            return cmp != 0 ? cmp : StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
        });

        return items;
    }

    private static string? GetSubjectFolder(string root, string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || NoteLibrary.SamePath(folder, root))
        {
            return null;
        }
        if (!NoteLibrary.IsAtOrBelow(folder, root))
        {
            return null;
        }
        string relative = Path.GetRelativePath(root, folder);
        int sep = relative.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
        return sep < 0 ? relative : relative[..sep];
    }

    private void ApplyFilter()
    {
        string query = FilterInput.Text.Trim();
        FilterHint.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        string? previousPath = (CoursewareList.SelectedItem as CoursewareChoiceItem)?.Path;
        var filtered = query.Length == 0
            ? _allItems
            : _allItems.Where(item =>
                item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Location.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        CoursewareList.ItemsSource = filtered;
        EmptyListText.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyListText.Text = _allItems.Count == 0
            ? Loc.Get("Str_Courseware_EmptyLibrary")
            : Loc.Get("Str_Courseware_NoMatch");

        if (filtered.Count > 0)
        {
            var restore = previousPath is not null
                ? filtered.FirstOrDefault(i => NoteLibrary.SamePath(i.Path, previousPath))
                : null;
            CoursewareList.SelectedItem = restore ?? filtered[0];
        }
        else
        {
            CoursewareList.SelectedItem = null;
        }

        UpdateSelectionState();
    }

    private void UpdateSelectionState()
    {
        var item = CoursewareList.SelectedItem as CoursewareChoiceItem;
        ConfirmButton.IsEnabled = item is not null;
        if (item is null)
        {
            PageCountHint.Text = "";
            return;
        }

        if (item.OpenPage is >= 1 && string.IsNullOrWhiteSpace(PageInput.Text))
        {
            PageInput.Text = item.OpenPage.Value.ToString(CultureInfo.InvariantCulture);
        }

        string[]? cachedPages = _textCache.ReadPreparedPages(item.Path);
        PageCountHint.Text = cachedPages is { Length: > 0 }
            ? Loc.Format("Str_Courseware_PageTotalHintFormat", cachedPages.Length)
            : Loc.Get("Str_Courseware_PageOptionalHint");

        UpdateAutoLabel();
    }

    private void UpdateAutoLabel()
    {
        if (_userCustomizedLabel || CoursewareList.SelectedItem is not CoursewareChoiceItem item)
        {
            return;
        }

        int? parsedPage = TryParseOptionalPage(out _);
        _suppressLabelSync = true;
        try
        {
            LabelInput.Text = CoursewareLinkParser.FormatDefaultLabel(item.Path, parsedPage);
        }
        finally
        {
            _suppressLabelSync = false;
        }
    }

    private int? TryParseOptionalPage(out string? error)
    {
        error = null;
        string raw = PageInput.Text.Trim();
        if (raw.Length == 0)
        {
            return null;
        }

        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int page) || page < 1)
        {
            error = Loc.Get("Str_Courseware_ErrInvalidPage");
            return null;
        }

        return page;
    }

    private void FilterInput_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void CoursewareList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CoursewareList.SelectedItem is CoursewareChoiceItem item)
        {
            if (item.OpenPage is >= 1)
            {
                PageInput.Text = item.OpenPage.Value.ToString(CultureInfo.InvariantCulture);
            }
            else if (e.RemovedItems.Count > 0 && e.RemovedItems[0] is CoursewareChoiceItem prev && prev.OpenPage.HasValue)
            {
                PageInput.Text = "";
            }
        }
        ClearError();
        UpdateSelectionState();
    }

    private void CoursewareList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (CoursewareList.SelectedItem is CoursewareChoiceItem)
        {
            TryConfirm();
        }
    }

    private void PageInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        PageHint.Visibility = string.IsNullOrEmpty(PageInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        ClearError();
        UpdateAutoLabel();
    }

    private void LabelInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressLabelSync)
        {
            return;
        }

        _userCustomizedLabel = !string.IsNullOrWhiteSpace(LabelInput.Text);
        if (!_userCustomizedLabel)
        {
            UpdateAutoLabel();
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => TryConfirm();

    private void TryConfirm()
    {
        if (CoursewareList.SelectedItem is not CoursewareChoiceItem item)
        {
            ShowError(Loc.Get("Str_Courseware_ErrSelectFirst"));
            return;
        }

        int? page = TryParseOptionalPage(out string? pageError);
        if (pageError is not null)
        {
            ShowError(pageError);
            PageInput.Focus();
            PageInput.SelectAll();
            return;
        }

        if (!File.Exists(item.Path))
        {
            ShowError(Loc.Get("Str_Courseware_ErrFileMissing"));
            return;
        }

        SelectedDocumentPath = item.Path;
        SelectedPage = page;
        SelectedLabel = string.IsNullOrWhiteSpace(LabelInput.Text)
            ? CoursewareLinkParser.FormatDefaultLabel(item.Path, page)
            : LabelInput.Text.Trim();
        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void ClearError()
    {
        ErrorText.Text = "";
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DialogResult = false;
        }
        else if (e.Key is Key.Down or Key.Up && FilterInput.IsKeyboardFocused && CoursewareList.Items.Count > 0)
        {
            int next = CoursewareList.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
            next = Math.Clamp(next, 0, CoursewareList.Items.Count - 1);
            CoursewareList.SelectedIndex = next;
            CoursewareList.ScrollIntoView(CoursewareList.SelectedItem);
            e.Handled = true;
        }
    }
}
