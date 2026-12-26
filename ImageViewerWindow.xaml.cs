using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace MyDesk;

public partial class ImageViewerWindow : Window
{
    private const double MinZoom = 0.1;
    private const double MaxZoom = 8.0;
    private const double WheelZoomFactor = 1.15;
    private const double ButtonZoomFactor = 1.25;
    private const double FitPadding = 24;

    private double _imageWidth;
    private double _imageHeight;
    private bool _hasImage;
    private bool _fitted = true;
    private bool _dragging;
    private Point _dragStartMouse;
    private Point _dragStartTranslate;

    public ImageViewerWindow(string imagePath, string? displayTitle = null)
    {
        InitializeComponent();

        Rect workArea = SystemParameters.WorkArea;
        Width = Math.Min(Width, workArea.Width * 0.9);
        Height = Math.Min(Height, workArea.Height * 0.9);

        string name = !string.IsNullOrWhiteSpace(displayTitle)
            ? displayTitle.Trim()
            : Path.GetFileName(imagePath);
        Title = Loc.Format("Str_ImgViewer_TitleFormat", name);
        TitleLabel.Text = name;

        LoadImage(imagePath);
    }

    private void LoadImage(string imagePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            {
                ShowLoadFailure(Loc.Get("Str_ImgViewer_LoadErrorMissing"));
                return;
            }

            var bitmap = new BitmapImage();
            using (var stream = File.OpenRead(imagePath))
            {
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
            }
            bitmap.Freeze();

            ViewerImage.Source = bitmap;
            _imageWidth = Math.Max(1, bitmap.Width);
            _imageHeight = Math.Max(1, bitmap.Height);
            _hasImage = true;
            MetaLabel.Text = $"{bitmap.PixelWidth} × {bitmap.PixelHeight} px · {Path.GetFileName(imagePath)}";
            Viewport.Cursor = Cursors.Hand;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or ArgumentException or FormatException or NotSupportedException or FileFormatException)
        {
            ShowLoadFailure(Loc.Format("Str_ImgViewer_LoadErrorDecodeFormat", error.Message));
        }
    }

    private void ShowLoadFailure(string detail)
    {
        _hasImage = false;
        ViewerImage.Visibility = Visibility.Collapsed;
        ErrorDetail.Text = detail;
        ErrorCard.Visibility = Visibility.Visible;
        MetaLabel.Text = Loc.Get("Str_ImgViewer_LoadFailedMeta");
        ZoomOutButton.IsEnabled = ZoomInButton.IsEnabled = FitButton.IsEnabled = ActualSizeButton.IsEnabled = false;
        ZoomLabel.Text = "--";
    }

    private void Viewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_hasImage || Viewport.ActualWidth <= 0 || Viewport.ActualHeight <= 0)
        {
            return;
        }

        if (_fitted)
        {
            FitToWindow();
        }
        else
        {
            ClampTranslate();
        }
    }

    internal void FitToWindow()
    {
        if (!_hasImage || Viewport.ActualWidth <= 0 || Viewport.ActualHeight <= 0)
        {
            return;
        }

        if (_dragging)
        {
            EndDrag();
        }

        double availW = Math.Max(1, Viewport.ActualWidth - FitPadding * 2);
        double availH = Math.Max(1, Viewport.ActualHeight - FitPadding * 2);
        double fitScale = Math.Min(availW / _imageWidth, availH / _imageHeight);
        // Do not upscale small images beyond 100% when fitting.
        fitScale = Math.Clamp(Math.Min(1.0, fitScale), MinZoom, MaxZoom);

        ImageScale.ScaleX = ImageScale.ScaleY = fitScale;
        CenterImage(fitScale);
        _fitted = true;
        UpdateZoomLabel();
    }

    private void SetZoomAt(double newScale, Point viewportAnchor)
    {
        if (!_hasImage)
        {
            return;
        }

        double oldScale = ImageScale.ScaleX;
        newScale = Math.Clamp(newScale, MinZoom, MaxZoom);
        if (Math.Abs(newScale - oldScale) < 0.0001)
        {
            return;
        }

        // Preserve image point under viewportAnchor.
        double imageX = (viewportAnchor.X - ImageTranslate.X) / oldScale;
        double imageY = (viewportAnchor.Y - ImageTranslate.Y) / oldScale;

        ImageScale.ScaleX = ImageScale.ScaleY = newScale;
        ImageTranslate.X = viewportAnchor.X - imageX * newScale;
        ImageTranslate.Y = viewportAnchor.Y - imageY * newScale;

        _fitted = false;
        ClampTranslate();
        if (_dragging)
        {
            _dragStartMouse = Mouse.GetPosition(Viewport);
            _dragStartTranslate = new Point(ImageTranslate.X, ImageTranslate.Y);
        }
        UpdateZoomLabel();
    }

    private void CenterImage(double scale)
    {
        double scaledW = _imageWidth * scale;
        double scaledH = _imageHeight * scale;
        ImageTranslate.X = (Viewport.ActualWidth - scaledW) / 2.0;
        ImageTranslate.Y = (Viewport.ActualHeight - scaledH) / 2.0;
    }

    private void ClampTranslate()
    {
        if (Viewport.ActualWidth <= 0 || Viewport.ActualHeight <= 0)
        {
            return;
        }

        double scaledW = _imageWidth * ImageScale.ScaleX;
        double scaledH = _imageHeight * ImageScale.ScaleY;
        double vw = Viewport.ActualWidth;
        double vh = Viewport.ActualHeight;

        // Keep at least part of the image comfortably reachable inside the viewport.
        double marginX = Math.Min(scaledW * 0.5, 80);
        double marginY = Math.Min(scaledH * 0.5, 80);

        if (scaledW <= vw)
        {
            ImageTranslate.X = Math.Clamp(ImageTranslate.X, -scaledW + marginX, vw - marginX);
        }
        else
        {
            ImageTranslate.X = Math.Clamp(ImageTranslate.X, vw - scaledW - 40, 40);
        }

        if (scaledH <= vh)
        {
            ImageTranslate.Y = Math.Clamp(ImageTranslate.Y, -scaledH + marginY, vh - marginY);
        }
        else
        {
            ImageTranslate.Y = Math.Clamp(ImageTranslate.Y, vh - scaledH - 40, 40);
        }
    }

    private void UpdateZoomLabel()
    {
        ZoomLabel.Text = $"{Math.Round(ImageScale.ScaleX * 100):0}%";
    }

    private Point ViewportCenter() => new(Viewport.ActualWidth / 2.0, Viewport.ActualHeight / 2.0);

    private void Viewport_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_hasImage || e.Delta == 0)
        {
            return;
        }

        e.Handled = true;
        double factor = e.Delta > 0 ? WheelZoomFactor : 1.0 / WheelZoomFactor;
        SetZoomAt(ImageScale.ScaleX * factor, e.GetPosition(Viewport));
    }

    private void Viewport_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_hasImage)
        {
            return;
        }

        if (e.ClickCount >= 2)
        {
            e.Handled = true;
            EndDrag();
            FitToWindow();
            return;
        }

        if (Viewport.CaptureMouse())
        {
            _dragging = true;
            _dragStartMouse = e.GetPosition(Viewport);
            _dragStartTranslate = new Point(ImageTranslate.X, ImageTranslate.Y);
            Viewport.Cursor = Cursors.ScrollAll;
            e.Handled = true;
        }
    }

    private void Viewport_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        Point current = e.GetPosition(Viewport);
        ImageTranslate.X = _dragStartTranslate.X + (current.X - _dragStartMouse.X);
        ImageTranslate.Y = _dragStartTranslate.Y + (current.Y - _dragStartMouse.Y);
        _fitted = false;
        ClampTranslate();
        e.Handled = true;
    }

    private void Viewport_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragging)
        {
            EndDrag();
            e.Handled = true;
        }
    }

    private void Viewport_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_dragging)
        {
            EndDrag();
        }
    }

    private void EndDrag()
    {
        _dragging = false;
        if (Viewport.IsMouseCaptured)
        {
            Viewport.ReleaseMouseCapture();
        }
        Viewport.Cursor = _hasImage ? Cursors.Hand : Cursors.Arrow;
    }

    private void ZoomOut_Click(object sender, RoutedEventArgs e) =>
        SetZoomAt(ImageScale.ScaleX / ButtonZoomFactor, ViewportCenter());

    private void ZoomIn_Click(object sender, RoutedEventArgs e) =>
        SetZoomAt(ImageScale.ScaleX * ButtonZoomFactor, ViewportCenter());

    private void Fit_Click(object sender, RoutedEventArgs e) => FitToWindow();

    private void ActualSize_Click(object sender, RoutedEventArgs e)
    {
        if (!_hasImage)
        {
            return;
        }

        ImageScale.ScaleX = ImageScale.ScaleY = 1.0;
        CenterImage(1.0);
        _fitted = false;
        UpdateZoomLabel();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key is Key.OemPlus or Key.Add)
        {
            e.Handled = true;
            SetZoomAt(ImageScale.ScaleX * ButtonZoomFactor, ViewportCenter());
        }
        else if (e.Key is Key.OemMinus or Key.Subtract)
        {
            e.Handled = true;
            SetZoomAt(ImageScale.ScaleX / ButtonZoomFactor, ViewportCenter());
        }
        else if (e.Key is Key.D0 or Key.NumPad0)
        {
            e.Handled = true;
            FitToWindow();
        }
    }
}
