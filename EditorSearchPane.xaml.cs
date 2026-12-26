using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace MyDesk;

internal sealed class EditorSearchMatchItem(LibrarySearchHit hit, Action onSelectionChanged) : INotifyPropertyChanged
{
    private bool _isSelected;

    public LibrarySearchHit Hit { get; } = hit;
    public string Match => Hit.Match;
    public string Snippet => Hit.Snippet;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
                return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            onSelectionChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class EditorSearchPane : UserControl
{
    private readonly NoteLibrary _library;
    private readonly SearchHistory _history;
    private readonly Func<string> _getNoteText;
    private readonly Func<IReadOnlyList<LibrarySearchHit>, string, string, int> _applyBatchReplace;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private string _notePath;
    private CancellationTokenSource? _search;
    private IReadOnlyList<EditorSearchMatchItem> _items = [];
    private int _activeIndex = -1;
    private bool _updatingInput;
    private bool _updatingSelection;
    private bool _applyingBatch;
    private bool _selectAfterSearch;

    internal string Query { get; private set; } = "";

    internal event Action<LibrarySearchHit, string, bool>? HitActivated;
    internal event EventHandler? CloseRequested;

    internal EditorSearchPane(NoteLibrary library, SearchHistory history, Func<string> getNoteText,
        Func<IReadOnlyList<LibrarySearchHit>, string, string, int> applyBatchReplace,
        string notePath)
    {
        _library = library;
        _history = history;
        _getNoteText = getNoteText;
        _applyBatchReplace = applyBatchReplace;
        _notePath = notePath;
        InitializeComponent();

        _history.Changed += OnHistoryChanged;
        _debounce.Tick += async (_, _) =>
        {
            _debounce.Stop();
            await SearchAsync(autoSelectNoteHit: _selectAfterSearch);
        };

        RefreshEmptyView();
    }

    internal void Close()
    {
        _history.Changed -= OnHistoryChanged;
        _debounce.Stop();
        _search?.Cancel();
        _search = null;
        string finalQuery = QueryInput.Text.Trim();
        if (finalQuery.Length > 0)
            _history.Add(finalQuery);
        _updatingInput = true;
        QueryInput.Clear();
        ReplaceInput.Clear();
        _updatingInput = false;
        Query = "";
    }

    internal void FocusInput()
    {
        QueryInput.Focus();
        QueryInput.SelectAll();
    }

    internal void Activate(string notePath)
    {
        bool noteChanged = !string.Equals(_notePath, notePath, StringComparison.OrdinalIgnoreCase);
        _notePath = notePath;
        FocusInput();
        if (noteChanged && QueryInput.Text.Trim().Length > 0)
            _ = SearchAsync(autoSelectNoteHit: false);
    }

    internal void UpdateContext(string notePath)
    {
        if (string.Equals(_notePath, notePath, StringComparison.OrdinalIgnoreCase))
            return;

        _notePath = notePath;
        if (QueryInput.Text.Trim().Length > 0)
            ScheduleSearch(autoSelectNoteHit: false);
    }

    internal void RefreshLocalizedStrings()
    {
        if (QueryInput.Text.Trim().Length > 0)
        {
            _ = SearchAsync(autoSelectNoteHit: false);
        }
    }

    internal void NotifyNoteTextChanged()
    {
        if (_applyingBatch || QueryInput.Text.Trim().Length == 0)
            return;

        ScheduleSearch(autoSelectNoteHit: false);
    }

    internal void StepNoteMatch(int delta, bool focusEditor = false)
    {
        if (_items.Count == 0 || Query.Length == 0)
            return;

        _history.Add(Query);
        int next = _activeIndex < 0
            ? (delta >= 0 ? 0 : _items.Count - 1)
            : (_activeIndex + delta + _items.Count) % _items.Count;
        ActivateNoteIndex(next, focusEditor);
    }

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        if (QueryInput.Text.Trim().Length == 0)
            RefreshHistoryView();
    }

    private void RefreshEmptyView()
    {
        bool empty = QueryInput.Text.Trim().Length == 0;
        if (empty)
        {
            SearchResults.Visibility = Visibility.Collapsed;
            RefreshHistoryView();
        }
        else
        {
            HistoryPanel.Visibility = Visibility.Collapsed;
            SearchResults.Visibility = Visibility.Visible;
        }
    }

    private void RefreshHistoryView()
    {
        var items = _history.Items.ToArray();
        HistoryList.ItemsSource = items;
        HistoryPanel.Visibility = items.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetStatus(string text)
    {
        SearchStatus.Text = text;
        SearchStatus.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateNavigationButtons()
    {
        bool enabled = _items.Count > 0;
        PreviousMatchButton.IsEnabled = enabled;
        NextMatchButton.IsEnabled = enabled;
    }

    private void OnItemSelectionChanged()
    {
        if (!_updatingSelection)
            UpdateBatchControls();
    }

    private void UpdateBatchControls()
    {
        int total = _items.Count;
        int selected = _items.Count(item => item.IsSelected);
        SelectAllCheckBox.IsEnabled = total > 0;
        SelectAllCheckBox.IsChecked = total == 0 || selected == 0
            ? false
            : selected == total ? true : null;
        BatchReplaceButton.IsEnabled = selected > 0;
        BatchDeleteButton.IsEnabled = selected > 0;
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        if (_items.Count == 0)
        {
            SelectAllCheckBox.IsChecked = false;
            return;
        }

        bool target = !_items.All(item => item.IsSelected);
        _updatingSelection = true;
        try
        {
            foreach (var item in _items)
                item.IsSelected = target;
        }
        finally
        {
            _updatingSelection = false;
        }

        UpdateBatchControls();
    }

    private async void HistoryItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: string term })
            return;

        _updatingInput = true;
        QueryInput.Text = term;
        QueryInput.CaretIndex = term.Length;
        _updatingInput = false;
        QueryInput.Focus();
        _history.Add(term);
        await SearchAsync(autoSelectNoteHit: false);
    }

    private void DeleteHistoryItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: string term })
        {
            _history.Remove(term);
            QueryInput.Focus();
        }
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        _history.Clear();
        QueryInput.Focus();
    }

    private async void BatchReplace_Click(object sender, RoutedEventArgs e) =>
        await RunBatchReplaceAsync(ReplaceInput.Text);

    private async void BatchDelete_Click(object sender, RoutedEventArgs e) =>
        await RunBatchReplaceAsync("");

    private async Task RunBatchReplaceAsync(string replacement)
    {
        if (Query.Length == 0 || _items.Count == 0)
            return;

        var selectedHits = _items.Where(item => item.IsSelected).Select(item => item.Hit).ToArray();
        if (selectedHits.Length == 0)
            return;

        _history.Add(Query);
        _applyingBatch = true;
        try
        {
            _applyBatchReplace(selectedHits, Query, replacement);
        }
        finally
        {
            _applyingBatch = false;
        }

        await SearchAsync(autoSelectNoteHit: false);
    }

    private void ScheduleSearch(bool autoSelectNoteHit)
    {
        _selectAfterSearch = autoSelectNoteHit;
        _debounce.Stop();
        _debounce.Start();
    }

    private void QueryInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingInput || !IsLoaded)
            return;

        if (QueryInput.Text.Trim().Length == 0)
        {
            _debounce.Stop();
            _search?.Cancel();
            Query = "";
            _items = [];
            _activeIndex = -1;
            SearchResults.ItemsSource = null;
            SetStatus("");
            UpdateNavigationButtons();
            UpdateBatchControls();
            RefreshEmptyView();
            return;
        }

        RefreshEmptyView();
        ScheduleSearch(autoSelectNoteHit: false);
    }

    private async Task SearchAsync(bool autoSelectNoteHit)
    {
        _debounce.Stop();
        _search?.Cancel();

        Query = QueryInput.Text.Trim();
        _items = [];
        _activeIndex = -1;
        SearchResults.ItemsSource = null;
        UpdateNavigationButtons();
        UpdateBatchControls();

        if (Query.Length == 0)
        {
            SetStatus("");
            RefreshEmptyView();
            return;
        }

        RefreshEmptyView();
        string query = Query;
        string notePath = _notePath;
        string text = _getNoteText();

        using var search = new CancellationTokenSource();
        _search = search;
        var token = search.Token;

        try
        {
            var results = await Task.Run(() => LibrarySearch.FindNote(_library, notePath, text, query, token), token);
            if (_search == search && !token.IsCancellationRequested)
            {
                ShowResults(results);
                if (autoSelectNoteHit && _items.Count > 0)
                    ActivateNoteIndex(0, focusEditor: false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (_search == search)
                _search = null;
        }
    }

    private void ShowResults(LibrarySearchUpdate update)
    {
        _items = update.Results.Select(hit => new EditorSearchMatchItem(hit, OnItemSelectionChanged)).ToArray();
        _activeIndex = -1;
        SearchResults.ItemsSource = _items;
        SetStatus(update.Status);
        UpdateNavigationButtons();
        UpdateBatchControls();
    }

    private void ActivateNoteIndex(int index, bool focusEditor)
    {
        if (index < 0 || index >= _items.Count)
            return;

        _activeIndex = index;
        var item = _items[index];
        SearchResults.SelectedIndex = index;
        SearchResults.ScrollIntoView(item);
        SetStatus(Loc.Format("Str_Search_MatchIndexFormat", index + 1, _items.Count));
        HitActivated?.Invoke(item.Hit, Query, focusEditor);
    }

    private void PreviousMatch_Click(object sender, RoutedEventArgs e) => StepNoteMatch(-1, focusEditor: false);

    private void NextMatch_Click(object sender, RoutedEventArgs e) => StepNoteMatch(1, focusEditor: false);

    private void OpenHit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: EditorSearchMatchItem item })
        {
            if (Query.Length > 0)
                _history.Add(Query);
            ActivateItem(item, focusEditor: true);
        }
    }

    private void SearchResults_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SearchResults.SelectedIndex >= 0 && SearchResults.SelectedIndex < _items.Count)
            _activeIndex = SearchResults.SelectedIndex;
    }

    private void ActivateItem(EditorSearchMatchItem item, bool focusEditor)
    {
        for (int i = 0; i < _items.Count; i++)
        {
            if (ReferenceEquals(_items[i], item))
            {
                ActivateNoteIndex(i, focusEditor);
                return;
            }
        }

        HitActivated?.Invoke(item.Hit, Query, focusEditor);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    private async void Pane_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
        else if (e.Key == Key.F3)
        {
            e.Handled = true;
            if (_debounce.IsEnabled)
            {
                await SearchAsync(autoSelectNoteHit: true);
                if (Query.Length > 0)
                    _history.Add(Query);
            }
            else
            {
                StepNoteMatch(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1, focusEditor: false);
            }
        }
        else if (e.Key == Key.Enter && QueryInput.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            string current = QueryInput.Text.Trim();
            if (current.Length > 0)
                _history.Add(current);

            if (_debounce.IsEnabled || !string.Equals(Query, current, StringComparison.Ordinal))
                await SearchAsync(autoSelectNoteHit: true);
            else
                StepNoteMatch(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1, focusEditor: false);
        }
        else if (e.Key == Key.Enter && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(SearchResults, source) is ListBoxItem { Content: EditorSearchMatchItem item })
        {
            e.Handled = true;
            if (Query.Length > 0)
                _history.Add(Query);
            ActivateItem(item, focusEditor: true);
        }
    }
}
