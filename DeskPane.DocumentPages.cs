using System.Globalization;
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

    private void OpenPagedPreview(string path, int page, bool allowShellFallback = false)
    {
        bool slides = NoteFiles.IsPowerPoint(path);
        var image = new Image { Stretch = Stretch.Uniform, Focusable = true };
        AutomationProperties.SetName(image, slides
            ? Loc.Get("Str_Doc_SlideAutoName")
            : Loc.Get("Str_Doc_DocPageAutoName"));
        DocumentContent.Content = image;
        _pageNumber = Math.Max(1, page);
        var load = new CancellationTokenSource();
        _pageLoad = load;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            _ = LoadPagedPreviewAsync(path, _pageNumber, slides, allowShellFallback, image, load)));
    }

    private async Task LoadPagedPreviewAsync(string path, int requestedPage, bool slides, bool allowShellFallback,
        Image image, CancellationTokenSource load)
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
            _isLoadingDocumentPreview = false;
            _documentPreviewErrorShown = false;
            _documentOpenedExternally = false;
            DocumentStatus.Text = "";
            ShowPage(image, rendered, page, _pagedPreview.PageCount);
            SlideNavigation.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (DocumentTextCache.IsReadError(error) || IsFileError(error))
        {
            if (!token.IsCancellationRequested && DocumentContent.Content == image)
            {
                if (allowShellFallback)
                {
                    ReleasePagedPreview();
                    OpenShellPreview(path);
                }
                else
                {
                    ShowDocumentPreviewError(path, error);
                }
            }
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

    private void SlidePageInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            CommitSlidePageJump();
            FocusDocument();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            SlidePageInput.Text = _pageNumber.ToString(CultureInfo.InvariantCulture);
            FocusDocument();
        }
    }

    private void SlidePageInput_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_pagedPreview is null)
        {
            return;
        }

        if (int.TryParse(SlidePageInput.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int page) &&
            page >= 1 && page <= _pagedPreview.PageCount && page != _pageNumber)
        {
            GoToPage(page);
        }
        else
        {
            SlidePageInput.Text = _pageNumber.ToString(CultureInfo.InvariantCulture);
        }
    }

    private void CommitSlidePageJump()
    {
        if (_pagedPreview is not { } preview)
        {
            return;
        }

        if (int.TryParse(SlidePageInput.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int page))
        {
            GoToPage(Math.Clamp(page, 1, preview.PageCount));
        }
        else
        {
            SlidePageInput.Text = _pageNumber.ToString(CultureInfo.InvariantCulture);
        }
    }

    private void DocumentSurface_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (DocumentContent.Content is Image image)
            image.Focus();
    }

    private void DocumentView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_pagedPreview is null || Keyboard.Modifiers != ModifierKeys.None ||
            _documentTextPane?.IsKeyboardFocusWithin == true ||
            _documentNotesPane?.IsKeyboardFocusWithin == true ||
            SlidePageInput.IsKeyboardFocusWithin)
        {
            return;
        }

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
        if (_pagedPreview is not null && e.Delta != 0 &&
            _documentTextPane?.IsMouseOver != true &&
            _documentNotesPane?.IsMouseOver != true)
        {
            e.Handled = true;
            MovePage(e.Delta > 0 ? -1 : 1);
        }
    }

    private void MovePage(int offset)
    {
        if (_pagedPreview is null)
        {
            return;
        }

        GoToPage(_pageNumber + offset);
    }

    internal void GoToPage(int targetPage)
    {
        if (_pagedPreview is not { } preview || _renderingPreview is not null || DocumentContent.Content is not Image image)
            return;

        int page = Math.Clamp(targetPage, 1, preview.PageCount);
        if (page == _pageNumber)
        {
            SlidePageInput.Text = _pageNumber.ToString(CultureInfo.InvariantCulture);
            UpdateLinkedNotesForPageChange();
            return;
        }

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
                ShowError(Loc.Get("Str_Doc_ShowPageFailedTitle"), error.Message);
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
        SlidePageInput.Text = page.ToString(CultureInfo.InvariantCulture);
        SlidePageNumber.Text = Loc.Format("Str_Doc_PageTotalFormat", count);
        PreviousSlideButton.IsEnabled = page > 1;
        NextSlideButton.IsEnabled = page < count;
        UpdateLinkedNotesForPageChange();
    }
}
