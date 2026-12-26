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
    private static readonly object AutomationSync = new();
    private static int _activeInstances;
    private readonly string _imagePath;
    private object? _application;
    private object? _presentation;
    private object? _slides;
    private bool _countedActive;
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
            throw new IOException(Loc.Get("Str_Doc_ErrPptNotFound"));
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
        lock (AutomationSync)
        {
            _application = Activator.CreateInstance(appType) ??
                throw new IOException(Loc.Get("Str_Doc_ErrPptLaunch"));
            _activeInstances++;
            _countedActive = true;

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
                    try
                    {
                        powerPoint.AutomationSecurity = originalSecurity;
                    }
                    catch (Exception error) when (error is COMException or InvalidComObjectException or RuntimeBinderException)
                    {
                    }
                }
            }
            finally
            {
                Release(presentations);
            }
        }

        dynamic presentation = _presentation!;
        _slides = presentation.Slides;
        Count = ((dynamic)_slides).Count;
        if (Count == 0)
        {
            throw new IOException(Loc.Get("Str_Doc_ErrPptNoSlides"));
        }

        object setup = presentation.PageSetup;
        try
        {
            double width = ((dynamic)setup).SlideWidth;
            double height = ((dynamic)setup).SlideHeight;
            if (width <= 0 || height <= 0 || !double.IsFinite(width) || !double.IsFinite(height))
            {
                throw new IOException(Loc.Get("Str_Doc_ErrPptInvalidSize"));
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
        lock (AutomationSync)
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
                _slides = _presentation = null;

                if (_countedActive)
                {
                    _countedActive = false;
                    _activeInstances = Math.Max(0, _activeInstances - 1);
                }

                if (_application is not null && _activeInstances == 0)
                {
                    TryQuitHiddenPowerPoint(_application);
                }

                Release(_application);
                _application = null;
                RemoveImage();
                try { Directory.Delete(Path.GetDirectoryName(_imagePath)!); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static void TryQuitHiddenPowerPoint(object application)
    {
        object? presentations = null;
        try
        {
            dynamic powerPoint = application;
            if ((int)powerPoint.Visible == MsoFalse)
            {
                presentations = powerPoint.Presentations;
                if ((int)((dynamic)presentations).Count == 0)
                {
                    Release(presentations);
                    presentations = null;
                    powerPoint.Quit();
                }
            }
        }
        catch (Exception error) when (error is COMException or InvalidComObjectException or RuntimeBinderException)
        {
        }
        finally
        {
            Release(presentations);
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
