using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace MyDesk;

internal sealed class DocumentTextSource : IDocumentPagePreview
{
    private const int DisableMacros = 3;
    private const int NoAlerts = 0;
    private const int DoNotSave = 0;
    private const int WordPdfFormat = 17;
    private const string DummyWordPassword = "__mydesk_no_password_prompt__";
    private readonly PdfTextDocument _pdf;
    private readonly string? _temporaryPdf;

    private DocumentTextSource(PdfTextDocument pdf, string? temporaryPdf)
    {
        _pdf = pdf;
        _temporaryPdf = temporaryPdf;
    }

    public int PageCount => _pdf.PageCount;
    public string ReadPage(int number) => _pdf.ReadPage(number);
    public BitmapSource Render(int number) => _pdf.Render(number);

    public static Task<DocumentTextSource> OpenAsync(string path, CancellationToken token)
    {
        var completion = new TaskCompletionSource<DocumentTextSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try { completion.SetResult(Open(path, token)); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { completion.SetCanceled(token); }
            catch (Exception error) { completion.SetException(error); }
        }) { IsBackground = true, Name = "MyDesk document text" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return completion.Task;
    }

    private static DocumentTextSource Open(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (NoteFiles.TypeLabel(path) == "PDF")
        {
            return new DocumentTextSource(new PdfTextDocument(path), null);
        }

        string directory = Directory.CreateTempSubdirectory("MyDesk-text-").FullName;
        string pdf = Path.Combine(directory, "pages.pdf");
        try
        {
            if (NoteFiles.IsPowerPoint(path))
            {
                using var slides = PowerPointSlides.Open(path);
                slides.ExportTextPages(pdf);
            }
            else
            {
                ExportWordPages(path, pdf);
            }

            token.ThrowIfCancellationRequested();
            return new DocumentTextSource(new PdfTextDocument(pdf), pdf);
        }
        catch
        {
            RemoveTemporaryPdf(pdf);
            throw;
        }
    }

    private static void ExportWordPages(string source, string pdf)
    {
        Type appType = Type.GetTypeFromProgID("Word.Application") ??
            throw new IOException(Loc.Get("Str_Doc_ErrWordRequired"));
        object application = Activator.CreateInstance(appType) ?? throw new IOException(Loc.Get("Str_Doc_ErrWordLaunch"));
        dynamic word = application;
        object? documents = null;
        object? document = null;
        try
        {
            word.DisplayAlerts = NoAlerts;
            word.AutomationSecurity = DisableMacros;
            documents = word.Documents;
            // Supplying non-empty dummy passwords causes Word to fail immediately on encrypted files
            // rather than hanging indefinitely on a hidden modal password prompt.
            document = ((dynamic)documents).Open(source, ConfirmConversions: false, ReadOnly: true,
                AddToRecentFiles: false, PasswordDocument: DummyWordPassword,
                WritePasswordDocument: DummyWordPassword, Visible: false, NoEncodingDialog: true);
            ((dynamic)document).ExportAsFixedFormat(pdf, WordPdfFormat, IncludeDocProps: false);
        }
        finally
        {
            try
            {
                if (document is not null)
                {
                    try { ((dynamic)document).Close(DoNotSave); }
                    catch (Exception error) when (error is COMException or InvalidComObjectException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
                }
            }
            finally
            {
                Release(document);
                Release(documents);
                try { word.Quit(DoNotSave); }
                catch (Exception error) when (error is COMException or InvalidComObjectException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
                finally { Release(application); }
            }
        }
    }

    public void Dispose()
    {
        _pdf.Dispose();
        if (_temporaryPdf is { } pdf)
            RemoveTemporaryPdf(pdf);
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
            Marshal.ReleaseComObject(value);
    }

    private static void RemoveTemporaryPdf(string pdf)
    {
        try
        {
            File.Delete(pdf);
            Directory.Delete(Path.GetDirectoryName(pdf)!);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
