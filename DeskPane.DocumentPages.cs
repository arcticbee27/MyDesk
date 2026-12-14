using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace MyDesk;

public partial class DeskPane
{
    private IDocumentPagePreview? _pagedPreview;
    private IDocumentPagePreview? _renderingPreview;
    private CancellationTokenSource? _pageLoad;
    private int _pageNumber = 1;

    private void OpenPagedPreview(string path, int page)
    {
        bool slides = NoteFiles.IsPowerPoint(path);
        var image = new Image { Stretch = Stretch.Uniform, Focusable = true };
        AutomationProperties.SetName(image, slides ? "幻灯片" : "文档页面");
        DocumentContent.Content = image;
        _pageNumber = page;
        var load = new CancellationTokenSource();
        _pageLoad = load;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            _ = LoadPagedPreviewAsync(path, page, slides, image, load)));
    }

    private async Task LoadPagedPreviewAsync(string path, int requestedPage, bool slides, Image image,
        CancellationTokenSource load)
    {
        var token = load.Token;
        IDocumentPagePreview? opened = null;
        try
        {
            token.ThrowIfCancellationRequested();
            opened = slides ? PowerPointSlides.Open(path) : await DocumentTextSource.OpenAsync(path, token);
            token.ThrowIfCancellationRequested();
            int page = Math.Clamp(requestedPage, 1, opened.PageCount);
            var rendered = slides ? opened.Render(page) : await Task.Run(() => opened.Render(page), token);
            if (token.IsCancellationRequested || DocumentContent.Content != image)
                return;

            _pagedPreview = opened;
            opened = null;
            DocumentStatus.Text = "";
            ShowPage(image, rendered, page, _pagedPreview.PageCount);
            SlideNavigation.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (DocumentTextCache.IsReadError(error) || IsFileError(error))
        {
            if (!token.IsCancellationRequested && DocumentContent.Content == image)
                ShowDocumentPreviewError(path, error);
        }
        finally
        {
            opened?.Dispose();
            if (_pageLoad == load)
                _pageLoad = null;
            load.Dispose();
            if (!token.IsCancellationRequested && string.Equals(_documentPath, path, StringComparison.Ordinal))
                _ = Host.DocumentText.WarmAsync(path);
        }
    }

    private void ReleasePagedPreview()
    {
        _pageLoad?.Cancel();
        _pageLoad = null;
        SlideNavigation.Visibility = Visibility.Collapsed;
        var preview = _pagedPreview;
        _pagedPreview = null;
        _pageNumber = 1;
        if (preview != _renderingPreview)
            preview?.Dispose();
    }

    private void PreviousSlide_Click(object sender, RoutedEventArgs e) => MovePage(-1);

    private void NextSlide_Click(object sender, RoutedEventArgs e) => MovePage(1);

    private void DocumentSurface_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (DocumentContent.Content is Image image)
            image.Focus();
    }

    private void DocumentView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_pagedPreview is null || Keyboard.Modifiers != ModifierKeys.None || _documentTextPane?.IsKeyboardFocusWithin == true)
            return;

        int offset = e.Key switch
        {
            Key.Left or Key.Up or Key.PageUp => -1,
            Key.Right or Key.Down or Key.PageDown => 1,
            _ => 0
        };
        if (offset != 0)
        {
            e.Handled = true;
            MovePage(offset);
        }
    }

    private void DocumentView_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_pagedPreview is not null && e.Delta != 0 && _documentTextPane?.IsMouseOver != true)
        {
            e.Handled = true;
            MovePage(e.Delta > 0 ? -1 : 1);
        }
    }

    private void MovePage(int offset)
    {
        if (_pagedPreview is not { } preview || _renderingPreview is not null || DocumentContent.Content is not Image image)
            return;

        int page = Math.Clamp(_pageNumber + offset, 1, preview.PageCount);
        if (page == _pageNumber)
            return;

        _renderingPreview = preview;
        try
        {
            var rendered = preview.Render(page);
            if (_pagedPreview == preview)
                ShowPage(image, rendered, page, preview.PageCount);
        }
        catch (Exception error) when (DocumentTextCache.IsReadError(error) || IsFileError(error))
        {
            if (_pagedPreview == preview)
                ShowError("显示页面失败", error.Message);
        }
        finally
        {
            _renderingPreview = null;
            if (_pagedPreview != preview)
                preview.Dispose();
        }
    }

    private void ShowPage(Image image, ImageSource rendered, int page, int count)
    {
        if ((page == 1 && PreviousSlideButton.IsKeyboardFocused) ||
            (page == count && NextSlideButton.IsKeyboardFocused))
        {
            image.Focus();
        }

        image.Source = rendered;
        _pageNumber = page;
        SlidePageNumber.Text = $"{page} / {count}";
        PreviousSlideButton.IsEnabled = page > 1;
        NextSlideButton.IsEnabled = page < count;
    }
}
