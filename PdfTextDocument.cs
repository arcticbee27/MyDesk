using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MyDesk;

internal sealed class PdfTextDocument : IDisposable
{
    // PDFium requires all calls to be serialized, including calls for different documents.
    private static readonly object Sync = new();
    private static readonly GetBlock ReadBlock = Read;
    private static int _openDocuments;
    private readonly FileStream _stream;
    private GCHandle _streamHandle;
    private nint _document;

    public PdfTextDocument(string path)
    {
        _stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        try
        {
            if (_stream.Length > uint.MaxValue)
            {
                throw new IOException(Loc.Get("Str_Doc_ErrPdfTooLarge"));
            }

            _streamHandle = GCHandle.Alloc(_stream);
            var access = new FileAccessData
            {
                Length = (uint)_stream.Length,
                Reader = Marshal.GetFunctionPointerForDelegate(ReadBlock),
                State = GCHandle.ToIntPtr(_streamHandle)
            };
            lock (Sync)
            {
                if (_openDocuments == 0)
                    FPDF_InitLibrary();
                _openDocuments++;
                try
                {
                    _document = FPDF_LoadCustomDocument(ref access, 0);
                    if (_document == 0)
                    {
                        throw new IOException(FPDF_GetLastError() switch
                        {
                            4 => Loc.Get("Str_Doc_ErrPdfPassword"),
                            5 => Loc.Get("Str_Doc_ErrPdfSecurity"),
                            _ => Loc.Get("Str_Doc_ErrPdfCorrupt")
                        });
                    }

                    PageCount = FPDF_GetPageCount(_document);
                    if (PageCount < 1)
                        throw new IOException(Loc.Get("Str_Doc_ErrPdfNoPages"));
                }
                catch
                {
                    CloseDocument();
                    throw;
                }
            }
        }
        catch
        {
            ReleaseStream();
            throw;
        }
    }

    public int PageCount { get; }

    public BitmapSource Render(int number)
    {
        const int maxEdge = 1920;
        const int includeAnnotations = 1;
        lock (Sync)
        {
            ObjectDisposedException.ThrowIf(_document == 0, this);
            nint page = FPDF_LoadPage(_document, number - 1);
            if (page == 0)
                throw new IOException(Loc.Format("Str_Doc_ErrPdfShowPageFormat", number));

            try
            {
                float width = FPDF_GetPageWidthF(page);
                float height = FPDF_GetPageHeightF(page);
                if (width <= 0 || height <= 0 || !float.IsFinite(width) || !float.IsFinite(height))
                    throw new IOException(Loc.Format("Str_Doc_ErrPdfPageSizeFormat", number));

                double scale = maxEdge / (double)Math.Max(width, height);
                int pixelsWide = Math.Max(1, (int)Math.Round(width * scale));
                int pixelsHigh = Math.Max(1, (int)Math.Round(height * scale));
                nint bitmap = FPDFBitmap_Create(pixelsWide, pixelsHigh, 0);
                if (bitmap == 0)
                    throw new IOException(Loc.Format("Str_Doc_ErrPdfRenderFormat", number));

                try
                {
                    FPDFBitmap_FillRect(bitmap, 0, 0, pixelsWide, pixelsHigh, 0xFFFFFFFF);
                    FPDF_RenderPageBitmap(bitmap, page, 0, 0, pixelsWide, pixelsHigh, 0, includeAnnotations);
                    int stride = FPDFBitmap_GetStride(bitmap);
                    var pixels = new byte[stride * pixelsHigh];
                    Marshal.Copy(FPDFBitmap_GetBuffer(bitmap), pixels, 0, pixels.Length);
                    var image = BitmapSource.Create(pixelsWide, pixelsHigh, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
                    image.Freeze();
                    return image;
                }
                finally { FPDFBitmap_Destroy(bitmap); }
            }
            finally { FPDF_ClosePage(page); }
        }
    }

    public unsafe string ReadPage(int number)
    {
        lock (Sync)
        {
            ObjectDisposedException.ThrowIf(_document == 0, this);
            nint page = FPDF_LoadPage(_document, number - 1);
            if (page == 0)
                throw new IOException(Loc.Format("Str_Doc_ErrPdfReadPageFormat", number));

            try
            {
                nint text = FPDFText_LoadPage(page);
                if (text == 0)
                    throw new IOException(Loc.Format("Str_Doc_ErrPdfReadTextFormat", number));

                try
                {
                    int count = FPDFText_CountChars(text);
                    if (count < 0)
                        throw new IOException(Loc.Format("Str_Doc_ErrPdfReadTextFormat", number));
                    if (count == 0)
                        return string.Empty;

                    var buffer = new char[checked(count + 1)];
                    fixed (char* destination = buffer)
                    {
                        int written = FPDFText_GetText(text, 0, count, destination);
                        return written > 1 ? new string(buffer, 0, written - 1).Trim() : string.Empty;
                    }
                }
                finally { FPDFText_ClosePage(text); }
            }
            finally { FPDF_ClosePage(page); }
        }
    }

    public void Dispose()
    {
        lock (Sync)
        {
            if (_document == 0)
                return;

            CloseDocument();
            ReleaseStream();
        }
    }

    private void CloseDocument()
    {
        if (_document != 0)
        {
            FPDF_CloseDocument(_document);
            _document = 0;
        }

        if (--_openDocuments == 0)
            FPDF_DestroyLibrary();
    }

    private void ReleaseStream()
    {
        if (_streamHandle.IsAllocated)
            _streamHandle.Free();
        _stream.Dispose();
    }

    private static unsafe int Read(nint state, uint position, nint buffer, uint size)
    {
        if (size > int.MaxValue)
            return 0;

        var input = (FileStream)GCHandle.FromIntPtr(state).Target!;
        try
        {
            input.Position = position;
            input.ReadExactly(new Span<byte>((void*)buffer, (int)size));
            return 1;
        }
        catch (IOException)
        {
            return 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileAccessData
    {
        public uint Length;
        public nint Reader;
        public nint State;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetBlock(nint state, uint position, nint buffer, uint size);

    private const string Library = "pdfium.dll";

    [DllImport(Library, ExactSpelling = true)] private static extern void FPDF_InitLibrary();
    [DllImport(Library, ExactSpelling = true)] private static extern void FPDF_DestroyLibrary();
    [DllImport(Library, ExactSpelling = true)] private static extern nint FPDF_LoadCustomDocument(ref FileAccessData access, nint password);
    [DllImport(Library, ExactSpelling = true)] private static extern uint FPDF_GetLastError();
    [DllImport(Library, ExactSpelling = true)] private static extern void FPDF_CloseDocument(nint document);
    [DllImport(Library, ExactSpelling = true)] private static extern int FPDF_GetPageCount(nint document);
    [DllImport(Library, ExactSpelling = true)] private static extern float FPDF_GetPageWidthF(nint page);
    [DllImport(Library, ExactSpelling = true)] private static extern float FPDF_GetPageHeightF(nint page);
    [DllImport(Library, ExactSpelling = true)] private static extern nint FPDFBitmap_Create(int width, int height, int alpha);
    [DllImport(Library, ExactSpelling = true)] private static extern int FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, uint color);
    [DllImport(Library, ExactSpelling = true)] private static extern int FPDFBitmap_GetStride(nint bitmap);
    [DllImport(Library, ExactSpelling = true)] private static extern nint FPDFBitmap_GetBuffer(nint bitmap);
    [DllImport(Library, ExactSpelling = true)] private static extern void FPDFBitmap_Destroy(nint bitmap);
    [DllImport(Library, ExactSpelling = true)] private static extern void FPDF_RenderPageBitmap(nint bitmap, nint page, int x, int y, int width, int height, int rotate, int flags);
    [DllImport(Library, ExactSpelling = true)] private static extern nint FPDF_LoadPage(nint document, int index);
    [DllImport(Library, ExactSpelling = true)] private static extern void FPDF_ClosePage(nint page);
    [DllImport(Library, ExactSpelling = true)] private static extern nint FPDFText_LoadPage(nint page);
    [DllImport(Library, ExactSpelling = true)] private static extern void FPDFText_ClosePage(nint text);
    [DllImport(Library, ExactSpelling = true)] private static extern int FPDFText_CountChars(nint text);
    [DllImport(Library, ExactSpelling = true)] private static extern unsafe int FPDFText_GetText(nint text, int start, int count, char* result);
}
