using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using Microsoft.CSharp.RuntimeBinder;

namespace MyDesk;

internal sealed class PowerPointSlides : IDocumentPagePreview
{
    private const int MsoTrue = -1;
    private const int MsoFalse = 0;
    private const int DisableMacros = 3;
    private const int MaxImageEdge = 1920;
    private readonly string _imagePath;
    private object? _application;
    private object? _presentation;
    private object? _slides;
    private int _pixelWidth;
    private int _pixelHeight;

    private PowerPointSlides(string directory)
    {
        _imagePath = Path.Combine(directory, "slide.png");
    }

    public int Count { get; private set; }
    int IDocumentPagePreview.PageCount => Count;

    public static PowerPointSlides Open(string path)
    {
        var appType = Type.GetTypeFromProgID("PowerPoint.Application") ??
            throw new IOException("找不到用于渲染幻灯片的 Microsoft PowerPoint。");
        var preview = new PowerPointSlides(Directory.CreateTempSubdirectory("MyDesk-slides-").FullName);
        try
        {
            preview.Load(appType, path);
            return preview;
        }
        catch
        {
            preview.Dispose();
            throw;
        }
    }

    private void Load(Type appType, string path)
    {
        _application = Activator.CreateInstance(appType) ??
            throw new IOException("无法启动 Microsoft PowerPoint。");
        dynamic powerPoint = _application;
        object presentations = powerPoint.Presentations;
        try
        {
            int originalSecurity = powerPoint.AutomationSecurity;
            try
            {
                powerPoint.AutomationSecurity = DisableMacros;
                // Open a hidden, read-only copy so closing the preview cannot close the user's original.
                _presentation = ((dynamic)presentations).Open(path, MsoTrue, MsoTrue, MsoFalse);
            }
            finally
            {
                powerPoint.AutomationSecurity = originalSecurity;
            }
        }
        finally
        {
            Release(presentations);
        }

        dynamic presentation = _presentation!;
        _slides = presentation.Slides;
        Count = ((dynamic)_slides).Count;
        if (Count == 0)
        {
            throw new IOException("这个文件没有幻灯片。");
        }

        object setup = presentation.PageSetup;
        try
        {
            double width = ((dynamic)setup).SlideWidth;
            double height = ((dynamic)setup).SlideHeight;
            if (width <= 0 || height <= 0 || !double.IsFinite(width) || !double.IsFinite(height))
            {
                throw new IOException("幻灯片尺寸无效。");
            }

            double scale = MaxImageEdge / Math.Max(width, height);
            _pixelWidth = Math.Max(1, (int)Math.Round(width * scale));
            _pixelHeight = Math.Max(1, (int)Math.Round(height * scale));
        }
        finally
        {
            Release(setup);
        }
    }

    public BitmapSource Render(int page)
    {
        ObjectDisposedException.ThrowIf(_slides is null, this);
        object slide = ((dynamic)_slides).Item(page);
        try
        {
            ((dynamic)slide).Export(_imagePath, "PNG", _pixelWidth, _pixelHeight);
            using var stream = File.OpenRead(_imagePath);
            var image = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            image.Freeze();
            return image;
        }
        finally
        {
            Release(slide);
            RemoveImage();
        }
    }

    internal void ExportTextPages(string path)
    {
        const int pdfFormat = 2;
        const int allSlides = 1;
        ObjectDisposedException.ThrowIf(_presentation is null, this);
        dynamic presentation = _presentation;
        object options = presentation.PrintOptions;
        object? ranges = null;
        object? range = null;
        try
        {
            ranges = ((dynamic)options).Ranges;
            range = ((dynamic)ranges).Add(1, Count);
            presentation.ExportAsFixedFormat(path, pdfFormat, PrintHiddenSlides: MsoTrue,
                PrintRange: range, RangeType: allSlides);
        }
        finally
        {
            Release(range);
            Release(ranges);
            Release(options);
        }
    }

    public void Dispose()
    {
        try
        {
            if (_presentation is not null)
            {
                ((dynamic)_presentation).Close();
            }
        }
        catch (Exception error) when (error is COMException or InvalidComObjectException or RuntimeBinderException)
        {
            // The user may already have closed PowerPoint.
        }
        finally
        {
            Release(_slides);
            Release(_presentation);
            Release(_application);
            _slides = _presentation = _application = null;
            RemoveImage();
            try { Directory.Delete(Path.GetDirectoryName(_imagePath)!); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private void RemoveImage()
    {
        try { File.Delete(_imagePath); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            Marshal.ReleaseComObject(value);
        }
    }
}
