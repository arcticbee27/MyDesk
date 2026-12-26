using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MyDesk;

public partial class DrawingWindow : Window
{
    private const int HistoryLimit = 60;
    private const double MinimumZoom = 0.5;
    private const double MaximumZoom = 2;
    private const double ZoomStep = 0.25;
    private DrawingShape? _shape;
    private Point? _shapeStart;
    private readonly List<DrawingState> _undo = [];
    private readonly List<DrawingState> _redo = [];
    private DrawingState _current = new(new StrokeCollection(), []);
    private bool _restoring;
    private bool _clippingStrokes;

    public DrawingWindow()
    {
        InitializeComponent();
        Paper.Strokes.StrokesChanged += Strokes_Changed;
        ApplyPen();
    }

    public byte[]? Image { get; private set; }

    private void Pen_Click(object sender, RoutedEventArgs e) => SelectTool(InkCanvasEditingMode.Ink);

    private void Eraser_Click(object sender, RoutedEventArgs e) => SelectTool(InkCanvasEditingMode.EraseByStroke);

    private void Shape_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Paper is not null && ShapePicker.SelectedItem is ComboBoxItem { Tag: string name } &&
            Enum.TryParse<DrawingShape>(name, out var shape))
        {
            SelectTool(InkCanvasEditingMode.None, shape);
        }
    }

    private void SelectTool(InkCanvasEditingMode mode, DrawingShape? shape = null)
    {
        CancelShape();
        SetTextMode(false);
        _shape = shape;
        if (shape is null)
        {
            ShapePicker.SelectedIndex = 0;
        }

        Paper.EditingMode = mode;
        Paper.UseCustomCursor = shape.HasValue;
        Paper.Cursor = shape.HasValue ? Cursors.Cross : null;
        PenButton.Style = ToolStyle(mode == InkCanvasEditingMode.Ink);
        EraserButton.Style = ToolStyle(mode == InkCanvasEditingMode.EraseByStroke);
    }

    private Style ToolStyle(bool selected) =>
        (Style)FindResource(selected ? "PrimaryButton" : "ToolbarButton");

    private void Paper_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_shape is null)
        {
            return;
        }

        e.Handled = true;
        Paper.Focus();
        if (Paper.CaptureMouse())
        {
            _shapeStart = PointOnPaper(e);
        }
    }

    private void Paper_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_shapeStart is null)
        {
            return;
        }

        e.Handled = true;
        var preview = ShapeAt(PointOnPaper(e));
        ShapePreview.Strokes.Clear();
        if (preview is not null)
        {
            ShapePreview.Strokes.Add(preview);
        }
    }

    private void Paper_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_shapeStart is null)
        {
            return;
        }

        e.Handled = true;
        var stroke = ShapeAt(PointOnPaper(e));
        CancelShape();
        if (stroke is not null)
        {
            Paper.Strokes.Add(stroke);
        }
    }

    private void Paper_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_shapeStart.HasValue && !Paper.IsMouseCaptured)
        {
            CancelShape();
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _dragOrigin is not null)
        {
            CancelTextDrag();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && _textMode && _selectedText.HasValue)
        {
            RemoveTextBox();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _shapeStart.HasValue)
        {
            CancelShape();
            e.Handled = true;
        }

        base.OnPreviewKeyDown(e);
    }

    private Stroke? ShapeAt(Point point) => _shape is DrawingShape shape && _shapeStart is Point start
        ? DrawingShapes.Create(shape, start, point, Paper.DefaultDrawingAttributes)
        : null;

    private Point PointOnPaper(MouseEventArgs e)
    {
        Point point = e.GetPosition(Paper);
        Rect bounds = VisiblePaperBounds();
        return new Point(Math.Clamp(point.X, bounds.Left, bounds.Right), Math.Clamp(point.Y, bounds.Top, bounds.Bottom));
    }

    private Rect CanvasBounds()
    {
        double w = Paper.ActualWidth > 0 ? Paper.ActualWidth : DrawingSurface.Width;
        double h = Paper.ActualHeight > 0 ? Paper.ActualHeight : DrawingSurface.Height;
        return new Rect(0, 0, Math.Max(1, w), Math.Max(1, h));
    }

    private Rect VisiblePaperBounds()
    {
        Rect canvas = CanvasBounds();
        double zoom = PaperScale?.ScaleX is > 0.01 ? PaperScale.ScaleX : 1.0;
        if (PaperScroll is null || PaperScroll.ViewportWidth <= 0 || PaperScroll.ViewportHeight <= 0)
        {
            return canvas;
        }

        var viewport = new Rect(
            PaperScroll.HorizontalOffset / zoom,
            PaperScroll.VerticalOffset / zoom,
            PaperScroll.ViewportWidth / zoom,
            PaperScroll.ViewportHeight / zoom);
        viewport.Intersect(canvas);
        return viewport.IsEmpty || viewport.Width < 1 || viewport.Height < 1 ? canvas : viewport;
    }

    internal static StrokeCollection ClipStrokeToBounds(Stroke stroke, Rect bounds)
    {
        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
        {
            return [];
        }

        bool anyOutside = false;
        foreach (StylusPoint pt in stroke.StylusPoints)
        {
            if (pt.X < bounds.Left || pt.X > bounds.Right || pt.Y < bounds.Top || pt.Y > bounds.Bottom)
            {
                anyOutside = true;
                break;
            }
        }

        if (!anyOutside)
        {
            return [stroke];
        }

        return stroke.GetClipResult(bounds);
    }

    private void CancelShape()
    {
        if (!_shapeStart.HasValue)
        {
            return;
        }

        _shapeStart = null;
        ShapePreview.Strokes.Clear();
        if (Paper.IsMouseCaptured)
        {
            Paper.ReleaseMouseCapture();
        }
    }

    private void PaperScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        DrawingSurface.Width = Math.Max(DrawingSurface.Width, Math.Floor(e.NewSize.Width));
        DrawingSurface.Height = Math.Max(DrawingSurface.Height, Math.Floor(e.NewSize.Height));
    }

    private void ZoomOut_Click(object sender, RoutedEventArgs e) =>
        SetZoom(PaperScale.ScaleX - ZoomStep, ViewportCenter());

    private void ZoomIn_Click(object sender, RoutedEventArgs e) =>
        SetZoom(PaperScale.ScaleX + ZoomStep, ViewportCenter());

    private void ZoomReset_Click(object sender, RoutedEventArgs e) => SetZoom(1, ViewportCenter());

    private void PaperScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            SetZoom(PaperScale.ScaleX + Math.Sign(e.Delta) * ZoomStep, e.GetPosition(PaperScroll));
        }
    }

    private Point ViewportCenter() => new(PaperScroll.ViewportWidth / 2, PaperScroll.ViewportHeight / 2);

    private void SetZoom(double zoom, Point anchor)
    {
        double previous = PaperScale.ScaleX;
        zoom = Math.Clamp(zoom, MinimumZoom, MaximumZoom);
        if (zoom == previous || Paper.IsMouseCaptureWithin || Paper.IsStylusCaptureWithin || TextLayer.IsMouseCaptured)
        {
            return;
        }

        var paperPoint = new Point((PaperScroll.HorizontalOffset + anchor.X) / previous,
            (PaperScroll.VerticalOffset + anchor.Y) / previous);
        PaperScale.ScaleX = PaperScale.ScaleY = zoom;
        PaperScroll.UpdateLayout();
        PaperScroll.ScrollToHorizontalOffset(paperPoint.X * zoom - anchor.X);
        PaperScroll.ScrollToVerticalOffset(paperPoint.Y * zoom - anchor.Y);
        ZoomResetButton.Content = $"{zoom:0%}";
        ZoomOutButton.IsEnabled = zoom > MinimumZoom;
        ZoomInButton.IsEnabled = zoom < MaximumZoom;
    }

    private void Color_Changed(object sender, SelectionChangedEventArgs e) => ApplyPen();

    private void Width_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => ApplyPen();

    private void ApplyPen()
    {
        if (Paper is null || WidthPicker is null || ColorPicker.SelectedItem is not ComboBoxItem selected)
        {
            return;
        }

        Paper.DefaultDrawingAttributes = new DrawingAttributes
        {
            Color = (Color)ColorConverter.ConvertFromString((string)selected.Tag),
            Width = WidthPicker.Value,
            Height = WidthPicker.Value,
            FitToCurve = true
        };
    }

    private void Strokes_Changed(object? sender, StrokeCollectionChangedEventArgs e)
    {
        if (_restoring || _clippingStrokes)
            return;

        if (e.Added.Count > 0)
        {
            Rect clipRect = VisiblePaperBounds();
            bool modified = false;
            var toRemove = new List<Stroke>();
            var toAdd = new StrokeCollection();

            foreach (Stroke stroke in e.Added)
            {
                StrokeCollection clipped = ClipStrokeToBounds(stroke, clipRect);
                if (clipped.Count == 1 && ReferenceEquals(clipped[0], stroke))
                {
                    continue;
                }

                modified = true;
                toRemove.Add(stroke);
                foreach (Stroke part in clipped)
                {
                    toAdd.Add(part);
                }
            }

            if (modified)
            {
                _clippingStrokes = true;
                try
                {
                    foreach (Stroke raw in toRemove)
                    {
                        Paper.Strokes.Remove(raw);
                    }
                    if (toAdd.Count > 0)
                    {
                        Paper.Strokes.Add(toAdd);
                    }
                }
                finally
                {
                    _clippingStrokes = false;
                }

                // If the entire stroke fell outside the pane and was erased, skip pushing a duplicate undo state.
                if (e.Removed.Count == 0 && toAdd.Count == 0 && toRemove.Count == e.Added.Count)
                {
                    RefreshCommands();
                    return;
                }
            }
        }

        RememberDrawing();
    }

    private void RememberDrawing()
    {
        if (_undo.Count == HistoryLimit)
        {
            _undo.RemoveAt(0);
        }

        _undo.Add(_current);
        _redo.Clear();
        _current = new(Paper.Strokes.Clone(), _texts.ToArray());
        RefreshCommands();
    }

    private void Undo_CanExecute(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _undo.Count > 0;

    private void Redo_CanExecute(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _redo.Count > 0;

    private void Undo_Executed(object sender, ExecutedRoutedEventArgs e) => Restore(_undo, _redo);

    private void Redo_Executed(object sender, ExecutedRoutedEventArgs e) => Restore(_redo, _undo);

    private void Restore(List<DrawingState> source, List<DrawingState> destination)
    {
        if (source.Count == 0)
        {
            return;
        }

        CancelTextDrag(restoreOrigin: false);
        CancelShape();

        destination.Add(_current);
        _current = source[^1];
        source.RemoveAt(source.Count - 1);
        _restoring = true;
        try
        {
            Paper.Strokes.Clear();
            Paper.Strokes.Add(_current.Strokes.Clone());
            _texts.Clear();
            _texts.AddRange(_current.Texts);
            RenderTextBoxes();
        }
        finally
        {
            _restoring = false;
        }

        RefreshCommands();
    }

    private void RefreshCommands()
    {
        InsertButton.IsEnabled = Paper.Strokes.Count > 0 || _texts.Count > 0;
        CommandManager.InvalidateRequerySuggested();
    }

    private void Insert_Click(object sender, RoutedEventArgs e)
    {
        if (Paper.Strokes.Count == 0 && _texts.Count == 0)
        {
            return;
        }

        Rect canvasRect = CanvasBounds();
        Rect bounds = DrawingBounds();
        bounds.Intersect(canvasRect);
        if (bounds.IsEmpty || bounds.Width < 1 || bounds.Height < 1)
        {
            ConfirmDialog.ShowNotice(this, Loc.Get("Str_Draw_InsertSketch"), Loc.Get("Str_Draw_EmptyCanvasMsg"));
            return;
        }

        bounds.Inflate(16, 16);
        int width = (int)Math.Ceiling(bounds.Width);
        int height = (int)Math.Ceiling(bounds.Height);
        if (width > 8192 || height > 8192 || (long)width * height > 25_000_000)
        {
            ConfirmDialog.ShowNotice(this, Loc.Get("Str_Draw_InsertSketch"), Loc.Get("Str_Draw_TooLargeMsg"));
            return;
        }

        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            context.PushTransform(new TranslateTransform(-bounds.Left, -bounds.Top));
            context.PushClip(new RectangleGeometry(canvasRect));
            Paper.Strokes.Draw(context);
            DrawTextBoxes(context);
            context.Pop();
            context.Pop();
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        Image = buffer.ToArray();
        DialogResult = true;
    }
}
