using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MyDesk;

public partial class LibrarySearchWindow : Window
{
    private readonly NoteLibrary _library;
    private readonly DocumentTextCache _cache;
    private readonly SearchHistory _history;
    private readonly IReadOnlyDictionary<string, string> _openNotes;
    private readonly string? _folder;
    private readonly ObservableCollection<LibrarySearchHit> _results = [];
    private LibrarySearchScope _scope;
    private CancellationTokenSource? _search;
    private bool _updatingInput;

    internal LibrarySearchHit? SelectedHit { get; private set; }
    internal string Query { get; private set; } = "";

    internal LibrarySearchWindow(MainWindow host, IReadOnlyDictionary<string, string> openNotes,
        LibrarySearchScope scope, string? folder)
    {
        _library = host.Library;
        _cache = host.DocumentText;
        _history = host.SearchHistory;
        _openNotes = openNotes;
        _folder = folder;
        _scope = scope == LibrarySearchScope.Folder && folder is not null ? LibrarySearchScope.Folder : LibrarySearchScope.Global;
        InitializeComponent();
        SearchResults.ItemsSource = _results;
        Owner = host;
        FolderScope.IsEnabled = folder is not null;
        FolderScope.IsChecked = _scope == LibrarySearchScope.Folder;
        GlobalScope.IsChecked = _scope == LibrarySearchScope.Global;
        UpdateScopeLocation();
        _history.Changed += OnHistoryChanged;
        RefreshEmptyState();

        Loaded += (_, _) => QueryInput.Focus();
        Closed += (_, _) =>
        {
            _history.Changed -= OnHistoryChanged;
            _search?.Cancel();
        };
    }

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        if (QueryInput.Text.Trim().Length == 0)
            RefreshHistoryView();
    }

    private void UpdateScopeLocation()
    {
        string? folder = _scope == LibrarySearchScope.Folder ? _folder : null;
        ScopeLocation.Text = folder is not null
            ? LibrarySearch.FolderLabel(_library, folder)
            : Loc.Get("Str_Search_EntireLibrary");
    }

    private void RefreshEmptyState()
    {
        bool empty = QueryInput.Text.Trim().Length == 0;
        if (empty)
        {
            _search?.Cancel();
            Query = "";
            _results.Clear();
            SearchResults.Visibility = Visibility.Collapsed;
            SetStatus("");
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

    private void QueryInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingInput)
            return;

        RefreshEmptyState();
    }

    private async void Search_Click(object sender, RoutedEventArgs e) => await SearchAsync(recordHistory: true);

    private async void Scope_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;

        _scope = sender == FolderScope ? LibrarySearchScope.Folder : LibrarySearchScope.Global;
        UpdateScopeLocation();
        if (QueryInput.Text.Trim().Length > 0)
            await SearchAsync(recordHistory: true);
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
        await SearchAsync(recordHistory: true);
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

    private async Task SearchAsync(bool recordHistory)
    {
        UpdateScopeLocation();
        _search?.Cancel();
        Query = QueryInput.Text.Trim();
        _results.Clear();
        if (Query.Length == 0)
        {
            RefreshEmptyState();
            return;
        }

        HistoryPanel.Visibility = Visibility.Collapsed;
        SearchResults.Visibility = Visibility.Visible;
        if (recordHistory)
            _history.Add(Query);

        string? folder = _scope == LibrarySearchScope.Folder ? _folder : null;
        string query = Query;
        using var search = new CancellationTokenSource();
        _search = search;
        var token = search.Token;
        SetStatus(Loc.Get("Str_Search_Searching"));
        var progress = new Progress<LibrarySearchUpdate>(update =>
        {
            if (_search == search && !token.IsCancellationRequested)
                ShowResults(update);
        });
        try
        {
            var results = await Task.Run(() => LibrarySearch.FindAsync(_library, _cache, _openNotes, query, progress, token, folder), token);
            if (_search == search && !token.IsCancellationRequested)
                ShowResults(results);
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
        // A single search appends hits in order. Keep existing result rows and their focus.
        for (int index = _results.Count; index < update.Results.Count; index++)
            _results.Add(update.Results[index]);
        SetStatus(update.Status);
    }

    private void SetStatus(string text)
    {
        SearchStatus.Text = text;
        SearchStatus.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OpenHit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LibrarySearchHit hit })
            OpenHit(hit);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(SearchResults, source) is ListBoxItem { Content: LibrarySearchHit hit })
        {
            e.Handled = true;
            OpenHit(hit);
        }
    }

    private void OpenHit(LibrarySearchHit hit)
    {
        if (Query.Length > 0)
            _history.Add(Query);
        SelectedHit = hit;
        DialogResult = true;
    }
}
