using System.Windows.Media.Imaging;

namespace MyDesk;

internal interface IDocumentPagePreview : IDisposable
{
    int PageCount { get; }
    BitmapSource Render(int number);
}
