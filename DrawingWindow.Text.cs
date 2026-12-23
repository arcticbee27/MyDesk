using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace MyDesk;

public partial class DrawingWindow
{
    private sealed record DrawingState(StrokeCollection Strokes, DrawingText[] Texts);
    private readonly List<DrawingText> _texts = [];
    private bool _textMode;
    private Guid? _selectedText;
    private DrawingText? _dragOrigin;
    private Point _dragPointer;

    private static readonly Typeface TextTypeface = new(new FontFamily("Segoe UI, Microsoft YaHei UI"),
        FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private void TextTool_Click(object sender, RoutedEventArgs e)
    {
        SelectTool(InkCanvasEditingMode.None);
        SetTextMode(true);
    }

    private void SetTextMode(bool enabled)
    {
        CancelTextDrag();
        _textMode = enabled;
        TextLayer.IsHitTestVisible = enabled;
        TextToolButton.Style = ToolStyle(enabled);
        RenderTextBoxes();
    }

    private void TextLayer_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_textMode)
            return;

        e.Handled = true;
        TextLayer.Focus();
        Point position = e.GetPosition(TextLayer);
        var element = e.OriginalSource as DependencyObject;
        while (element is not null && element != TextLayer)
        {
            if (element is FrameworkElement { Tag: Guid id } && _texts.Find(item => item.Id == id) is { } selected)
            {
                _selectedText = id;
                if (e.ClickCount >= 2)
                {
                    EditTextBox(selected);
                }
                else
                {
                    _dragPointer = position;
                    if (TextLayer.CaptureMouse())
                        _dragOrigin = selected;
                    RenderTextBoxes();
                }
                return;
            }
            element = VisualTreeHelper.GetParent(element);
        }

        AddTextBox(position);
    }

    private void AddTextBox(Point position)
    {
        var label = new DrawingText(Guid.NewGuid(), "", 22, Paper.DefaultDrawingAttributes.Color, position, 0, 1);
        EditTextBox(label);
    }

    private void EditSelectedText_Click(object sender, RoutedEventArgs e)
    {
        if (_texts.Find(item => item.Id == _selectedText) is { } selected)
            EditTextBox(selected);
    }

    private void EditTextBox(DrawingText label)
    {
        var dialog = new DrawingTextDialog(this, label);
        if (dialog.ShowDialog() == true && dialog.Result is { } edited)
        {
            edited = ClampTextToCanvas(edited);
            ReplaceTextBox(edited);
            _selectedText = edited.Id;
            RememberDrawing();
            RenderTextBoxes();
        }
    }

    private void RemoveSelectedText_Click(object sender, RoutedEventArgs e) => RemoveTextBox();

    private void RemoveTextBox()
    {
        CancelTextDrag(restoreOrigin: false);
        if (_texts.RemoveAll(item => item.Id == _selectedText) > 0)
        {
            _selectedText = null;
            RememberDrawing();
            RenderTextBoxes();
        }
    }

    private void TextLayer_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragOrigin is not { } origin)
            return;

        Vector offset = e.GetPosition(TextLayer) - _dragPointer;
        DrawingText moved = ClampTextToCanvas(origin with { Position = origin.Position + offset });
        ReplaceTextBox(moved);
        RenderTextBoxes();
        e.Handled = true;
    }

    private DrawingText ClampTextToCanvas(DrawingText label)
    {
        double canvasW = TextLayer.ActualWidth > 0 ? TextLayer.ActualWidth : DrawingSurface.Width;
        double canvasH = TextLayer.ActualHeight > 0 ? TextLayer.ActualHeight : DrawingSurface.Height;
        if (canvasW <= 1 || canvasH <= 1)
        {
            return label;
        }

        Rect localBounds = TextBounds(FormatBox(label));
        Rect worldBounds = TextTransform(label).TransformBounds(localBounds);

        double dx = 0;
        if (worldBounds.Width <= canvasW)
        {
            if (worldBounds.Left < 0)
            {
                dx = -worldBounds.Left;
            }
            else if (worldBounds.Right > canvasW)
            {
                dx = canvasW - worldBounds.Right;
            }
        }
        else
        {
            if (worldBounds.Left > 0)
            {
                dx = -worldBounds.Left;
            }
            else if (worldBounds.Right < canvasW)
            {
                dx = canvasW - worldBounds.Right;
            }
        }

        double dy = 0;
        if (worldBounds.Height <= canvasH)
        {
            if (worldBounds.Top < 0)
            {
                dy = -worldBounds.Top;
            }
            else if (worldBounds.Bottom > canvasH)
            {
                dy = canvasH - worldBounds.Bottom;
            }
        }
        else
        {
            if (worldBounds.Top > 0)
            {
                dy = -worldBounds.Top;
            }
            else if (worldBounds.Bottom < canvasH)
            {
                dy = canvasH - worldBounds.Bottom;
            }
        }

        if (dx == 0 && dy == 0)
        {
            return label;
        }

        return label with { Position = new Point(label.Position.X + dx, label.Position.Y + dy) };
    }

    private void TextLayer_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragOrigin is not { } origin)
            return;

        _dragOrigin = null;
        TextLayer.ReleaseMouseCapture();
        if (_texts.Find(item => item.Id == origin.Id) != origin)
            RememberDrawing();
        e.Handled = true;
    }

    private void TextLayer_LostCapture(object sender, MouseEventArgs e) => CancelTextDrag();

    private void CancelTextDrag(bool restoreOrigin = true)
    {
        if (_dragOrigin is not { } origin)
            return;

        _dragOrigin = null;
        if (restoreOrigin)
            ReplaceTextBox(origin);
        if (TextLayer.IsMouseCaptured)
            TextLayer.ReleaseMouseCapture();
        if (restoreOrigin)
            RenderTextBoxes();
    }

    private void ReplaceTextBox(DrawingText label)
    {
        int index = _texts.FindIndex(item => item.Id == label.Id);
        if (index >= 0)
            _texts[index] = label;
        else
            _texts.Add(label);
    }

    private static FormattedText FormatBox(DrawingText label)
    {
        return new FormattedText(label.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, TextTypeface,
            label.FontSize, new SolidColorBrush(label.Color), 1.0) { MaxTextWidth = 430 };
    }

    private static Rect TextBounds(FormattedText text) =>
        new(0, 0, Math.Max(1, text.WidthIncludingTrailingWhitespace), Math.Max(1, text.Height));

    private static MatrixTransform TextTransform(DrawingText label)
    {
        Matrix transform = Matrix.Identity;
        transform.Scale(label.Scale, label.Scale);
        transform.Rotate(label.Angle);
        transform.Translate(label.Position.X, label.Position.Y);
        return new MatrixTransform(transform);
    }

    private void RenderTextBoxes()
    {
        TextLayer.Children.Clear();
        foreach (var label in _texts)
        {
            var text = FormatBox(label);
            Rect size = TextBounds(text);
            var drawing = new DrawingGroup();
            using (var context = drawing.Open())
            {
                context.DrawRectangle(Brushes.Transparent, null, size);
                context.DrawText(text, new Point(0, 0));
            }

            var box = new Grid
            {
                Tag = label.Id,
                Width = size.Width,
                Height = size.Height,
                Background = Brushes.Transparent,
                RenderTransform = TextTransform(label),
                Cursor = _textMode ? Cursors.SizeAll : null
            };
            box.Children.Add(new Image { Source = new DrawingImage(drawing), Stretch = Stretch.Fill, IsHitTestVisible = false });
            if (_textMode && label.Id == _selectedText)
            {
                box.Children.Add(new Border
                {
                    BorderThickness = new Thickness(1),
                    BorderBrush = (Brush)FindResource("Accent"),
                    IsHitTestVisible = false
                });
            }
            TextLayer.Children.Add(box);
        }
        EditTextButton.Visibility = RemoveTextButton.Visibility =
            _textMode ? Visibility.Visible : Visibility.Collapsed;
        EditTextButton.IsEnabled = RemoveTextButton.IsEnabled = _texts.Any(item => item.Id == _selectedText);
    }

    private Rect DrawingBounds()
    {
        Rect bounds = Paper.Strokes.GetBounds();
        foreach (var label in _texts)
        {
            bounds.Union(TextTransform(label).TransformBounds(TextBounds(FormatBox(label))));
        }
        return bounds;
    }

    private void DrawTextBoxes(DrawingContext context)
    {
        foreach (var label in _texts)
        {
            context.PushTransform(TextTransform(label));
            context.DrawText(FormatBox(label), new Point(0, 0));
            context.Pop();
        }
    }
}
