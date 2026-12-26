using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;

namespace MyDesk;

internal sealed class DocumentPreview : HwndHost
{
    private const uint LocalServer = 4;
    private const uint ReadOnly = 0; // STGM_READ
    private const uint ShareDenyNone = 0x40; // STGM_SHARE_DENY_NONE
    private const uint ShellExtensionAssociation = 16;
    private const uint ChildWindow = 0x40000000;
    private const uint VisibleWindow = 0x10000000;
    private const uint ClipChildWindows = 0x02000000;
    private const uint ClipSiblingWindows = 0x04000000;
    private static readonly Guid PreviewInterfaceId = typeof(IPreviewHandler).GUID;
    private IPreviewHandler? _handler;

    public void Open(string path)
    {
        if (Handle == IntPtr.Zero)
        {
            throw new InvalidOperationException(Loc.Get("Str_Doc_ErrPreviewNotCreated"));
        }

        UnloadHandler();

        Guid classId = FindHandler(Path.GetExtension(path));
        Guid interfaceId = PreviewInterfaceId;
        CheckResult(CoCreateInstance(ref classId, IntPtr.Zero, LocalServer, ref interfaceId, out var handler));
        _handler = handler;

        try
        {
            InitializeHandler(handler, path);
            if (!GetClientRect(Handle, out var bounds))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            CheckResult(handler.SetWindow(Handle, in bounds));
            CheckResult(handler.DoPreview());
        }
        catch
        {
            UnloadHandler();
            throw;
        }
    }

    private void UnloadHandler()
    {
        if (_handler is not { } handler)
        {
            return;
        }

        _handler = null;
        try
        {
            handler.Unload();
        }
        catch (Exception error) when (error is COMException or InvalidComObjectException)
        {
        }
        finally
        {
            Marshal.ReleaseComObject(handler);
        }
    }

    private static Guid FindHandler(string extension)
    {
        string interfaceId = PreviewInterfaceId.ToString("B");
        var buffer = new StringBuilder(64);
        uint length = (uint)buffer.Capacity;
        if (AssocQueryString(0, ShellExtensionAssociation, extension, interfaceId, buffer, ref length) == 0 &&
            Guid.TryParse(buffer.ToString(), out Guid handler))
        {
            return handler;
        }

        // Some preview handlers, including Office's, are registered directly on the extension.
        using var registration = Registry.ClassesRoot.OpenSubKey($@"{extension}\shellex\{interfaceId}");
        return Guid.TryParse(registration?.GetValue(null) as string, out handler)
            ? handler
            : throw new IOException(Loc.Get("Str_Doc_ErrNoPreviewHandler"));
    }

    private static void InitializeHandler(IPreviewHandler handler, string path)
    {
        if (handler is IInitializeWithStream fromStream)
        {
            CheckResult(SHCreateStreamOnFileEx(path, ReadOnly | ShareDenyNone, 0, false, IntPtr.Zero, out var stream));
            try { CheckResult(fromStream.Initialize(stream, ReadOnly)); }
            finally { Marshal.ReleaseComObject(stream); }
        }
        else if (handler is IInitializeWithFile fromFile)
        {
            CheckResult(fromFile.Initialize(path, ReadOnly));
        }
        else if (handler is IInitializeWithItem fromItem)
        {
            var shellItemId = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
            CheckResult(SHCreateItemFromParsingName(path, IntPtr.Zero, ref shellItemId, out var item));
            try { CheckResult(fromItem.Initialize(item, ReadOnly)); }
            finally { Marshal.ReleaseComObject(item); }
        }
        else
        {
            throw new IOException(Loc.Get("Str_Doc_ErrPreviewCannotRead"));
        }
    }

    private static void CheckResult(int result)
    {
        if (result < 0)
        {
            throw new COMException(Marshal.GetExceptionForHR(result)?.Message, result);
        }
    }

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        var window = CreateWindowEx(0, "Static", "", ChildWindow | VisibleWindow | ClipChildWindows | ClipSiblingWindows,
            0, 0, 1, 1, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        return new HandleRef(this, window);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            UnloadHandler();
        }

        base.Dispose(disposing);
    }

    protected override void DestroyWindowCore(HandleRef window)
    {
        UnloadHandler();
        DestroyWindow(window.Handle);
    }

    protected override void OnWindowPositionChanged(Rect bounds)
    {
        base.OnWindowPositionChanged(bounds);
        if (_handler is { } handler && GetClientRect(Handle, out var client))
        {
            handler.SetRect(in client);
        }
    }

    protected override bool TabIntoCore(TraversalRequest request) =>
        _handler is { } handler && handler.SetFocus() == 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("8895b1c6-b41f-4c1c-a562-0d564250836f")]
    private interface IPreviewHandler
    {
        [PreserveSig] int SetWindow(IntPtr window, in NativeRect rect);
        [PreserveSig] int SetRect(in NativeRect rect);
        [PreserveSig] int DoPreview();
        [PreserveSig] int Unload();
        [PreserveSig] int SetFocus();
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f")]
    private interface IInitializeWithStream
    {
        [PreserveSig] int Initialize(IStream stream, uint mode);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("b7d14566-0509-4cce-a71f-0a554233bd9b")]
    private interface IInitializeWithFile
    {
        [PreserveSig] int Initialize([MarshalAs(UnmanagedType.LPWStr)] string path, uint mode);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("7f73be3f-fb79-493c-a6c7-7ee14e245841")]
    private interface IInitializeWithItem
    {
        [PreserveSig] int Initialize([MarshalAs(UnmanagedType.Interface)] object item, uint mode);
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(ref Guid classId, IntPtr outer, uint context, ref Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out IPreviewHandler handler);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(uint flags, uint association, string extension, string extra,
        StringBuilder output, ref uint length);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateStreamOnFileEx(string path, uint mode, uint attributes, bool create,
        IntPtr template, out IStream stream);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out object item);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint extendedStyle, string className, string name, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool GetClientRect(IntPtr window, out NativeRect rect);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DestroyWindow(IntPtr window);
}
