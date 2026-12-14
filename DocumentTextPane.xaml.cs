using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MyDesk;

public partial class DocumentTextPane : UserControl
{
    private readonly DocumentTextCache _cache;
    private readonly string _path;
    private readonly int _initialPage;
    private readonly Func<bool> _shouldFocusPageInput;
    private readonly CancellationTokenSource _lifetime = new();
    private string[]? _pages;
    private string _copyText = string.Empty;

    internal DocumentTextPane(DocumentTextCache cache, string path, int initialPage, Func<bool> shouldFocusPageInput)
    {
        _cache = cache;
        _path = path;
        _initialPage = initialPage;
        _shouldFocusPageInput = shouldFocusPageInput;
        InitializeComponent();
        FileName.Text = Path.GetFileName(path);
        FileName.ToolTip = FileName.Text;
        Loaded += LoadText;
    }

    internal event EventHandler? CloseRequested;

    internal void Close()
    {
        Loaded -= LoadText;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    internal void FocusPageInput()
    {
        if (PageInput.IsEnabled && PageInput.Focus())
            PageInput.SelectAll();
    }

    private async void LoadText(object sender, RoutedEventArgs e)
    {
        Loaded -= LoadText;
        var token = _lifetime.Token;
        try
        {
            string[] pages = await _cache.PrepareAsync(_path).WaitAsync(token);
            if (token.IsCancellationRequested)
                return;

            _pages = pages;
            PageLabel.Text = $"页码（共 {pages.Length} 页）";
            int initialPage = Math.Clamp(_initialPage, 1, pages.Length);
            PageInput.Text = initialPage.ToString(CultureInfo.InvariantCulture);
            PageInput.IsEnabled = AllPagesButton.IsEnabled = ExtractButton.IsEnabled = true;
            ShowPages([initialPage], pages);
            if (_shouldFocusPageInput())
                FocusPageInput();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (DocumentTextCache.IsReadError(error))
        {
            if (!token.IsCancellationRequested)
                Status.Text = $"无法读取文档。{error.Message}";
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void Pane_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
        else if (e.Key == Key.Enter && PageInput.IsKeyboardFocusWithin && ExtractButton.IsEnabled)
        {
            e.Handled = true;
            Extract_Click(sender, e);
        }
    }

    private void Extract_Click(object sender, RoutedEventArgs e)
    {
        if (_pages is not { } pages)
            return;

        try { ShowPages(DocumentPages.Parse(PageInput.Text, pages.Length), pages); }
        catch (FormatException error)
        {
            Status.Text = error.Message;
            PageInput.Focus();
        }
    }

    private void ShowPages(int[] selected, string[] pages)
    {
        const string separator = "\r\n\r\n";
        ResultText.Text = string.Join(separator, selected.Select(number =>
        {
            string text = pages[number - 1];
            return $"第 {number} 页\r\n{(text.Length == 0 ? "本页没有可提取的文字。" : text)}";
        }));
        ResultText.ScrollToHome();
        _copyText = string.Join(separator, selected.Select(number => pages[number - 1]).Where(text => text.Length != 0));
        CopyButton.IsEnabled = _copyText.Length != 0;
        int emptyPages = selected.Count(number => pages[number - 1].Length == 0);
        Status.Text = emptyPages == 0 ? $"已显示 {selected.Length} 页。" :
            $"已显示 {selected.Length} 页，其中 {emptyPages} 页没有可提取的文字。";
    }

    private void AllPages_Click(object sender, RoutedEventArgs e)
    {
        if (_pages is { } pages)
            PageInput.Text = pages.Length == 1 ? "1" : $"1-{pages.Length}";
    }

    private void PageInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_pages is null)
            return;

        ResultText.Clear();
        Status.Text = string.Empty;
        _copyText = string.Empty;
        CopyButton.IsEnabled = false;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_copyText);
            Status.Text = "已复制文字。";
        }
        catch (ExternalException)
        {
            Status.Text = "剪贴板暂时不可用，请重试。";
        }
    }

}
