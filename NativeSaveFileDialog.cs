using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MyDesk;

internal readonly record struct SaveFileFilter(string Name, string Pattern, string Extension);

internal static class NativeSaveFileDialog
{
    private const uint FosOverwritePrompt = 0x00000002;
    private const uint FosForceFileSystem = 0x00000040;
    private const uint FosAllowMultiSelect = 0x00000200;
    private const uint FosPathMustExist = 0x00000800;
    private const uint FosFileMustExist = 0x00001000;
    private const uint FosNoReadOnlyReturn = 0x00008000;
    private const uint SigdnFileSysPath = 0x80058000;
    private const int HrCancelled = unchecked((int)0x800704C7);
    private const uint ClsctxInprocServer = 1;

    private static readonly Guid ClsidFileOpenDialog = new("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7");
    private static readonly Guid IidFileDialog = new("42F85136-DB7E-439C-85F1-E4075D135FC8");
    private static readonly Guid IidShellItem = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");

    /// <summary>
    /// Uses CLSID_FileOpenDialog without FOS_FILEMUSTEXIST so Windows Shell's hardcoded
    /// read-only block on CLSID_FileSaveDialog never prevents overwriting read-only targets,
    /// while confirming overwrite with MyDesk's themed dialog.
    /// </summary>
    internal static string? Show(
        Window owner,
        string title,
        string fileName,
        IReadOnlyList<SaveFileFilter> filters,
        int filterIndex = 1,
        string? initialDirectory = null)
    {
        string currentName = fileName;
        string? currentDirectory = initialDirectory;
        int currentFilterIndex = Math.Clamp(filterIndex, 1, Math.Max(1, filters.Count));

        while (true)
        {
            string? picked = ShowOnce(owner, title, currentName, filters, ref currentFilterIndex, currentDirectory);
            if (picked is null)
            {
                return null;
            }

            if (File.Exists(picked))
            {
                bool isReadOnly = false;
                try
                {
                    isReadOnly = (File.GetAttributes(picked) & FileAttributes.ReadOnly) != 0;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                }

                string prompt = isReadOnly
                    ? Loc.Format("Str_SaveDlg_ConfirmOverwriteReadOnlyFormat", Path.GetFileName(picked))
                    : Loc.Format("Str_SaveDlg_ConfirmOverwriteFormat", Path.GetFileName(picked));
                bool overwrite = ConfirmDialog.Show(
                    owner,
                    title,
                    prompt,
                    confirmText: Loc.Get("Str_Common_Replace"),
                    isDanger: true);
                if (!overwrite)
                {
                    currentDirectory = Path.GetDirectoryName(picked);
                    currentName = Path.GetFileName(picked);
                    continue;
                }
            }

            return picked;
        }
    }

    private static string? ShowOnce(
        Window owner,
        string title,
        string fileName,
        IReadOnlyList<SaveFileFilter> filters,
        ref int filterIndex,
        string? initialDirectory)
    {
        Guid clsid = ClsidFileOpenDialog;
        Guid iid = IidFileDialog;
        int hr = CoCreateInstance(ref clsid, IntPtr.Zero, ClsctxInprocServer, ref iid, out var dialog);
        Marshal.ThrowExceptionForHR(hr);

        IShellItem? folderItem = null;
        IShellItem? resultItem = null;
        try
        {
            Marshal.ThrowExceptionForHR(dialog.GetOptions(out uint options));
            options |= FosForceFileSystem | FosPathMustExist;
            options &= ~(FosOverwritePrompt | FosAllowMultiSelect | FosFileMustExist | FosNoReadOnlyReturn);
            Marshal.ThrowExceptionForHR(dialog.SetOptions(options));
            Marshal.ThrowExceptionForHR(dialog.SetTitle(title));
            Marshal.ThrowExceptionForHR(dialog.SetOkButtonLabel(Loc.Get("Str_Common_Save")));
            Marshal.ThrowExceptionForHR(dialog.SetFileNameLabel(Loc.Get("Str_SaveDlg_FileNameLabel")));
            Marshal.ThrowExceptionForHR(dialog.SetFileName(fileName));

            if (filters.Count > 0)
            {
                var specs = new ComDlgFilterSpec[filters.Count];
                for (int i = 0; i < filters.Count; i++)
                {
                    specs[i] = new ComDlgFilterSpec
                    {
                        Name = filters[i].Name,
                        Spec = filters[i].Pattern
                    };
                }

                Marshal.ThrowExceptionForHR(dialog.SetFileTypes((uint)specs.Length, specs));
                Marshal.ThrowExceptionForHR(dialog.SetFileTypeIndex((uint)filterIndex));
                string defaultExt = filters[filterIndex - 1].Extension.TrimStart('.');
                if (!string.IsNullOrEmpty(defaultExt))
                {
                    Marshal.ThrowExceptionForHR(dialog.SetDefaultExtension(defaultExt));
                }
            }

            if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
            {
                Guid shellItemId = IidShellItem;
                if (SHCreateItemFromParsingName(initialDirectory, IntPtr.Zero, ref shellItemId, out folderItem) == 0 &&
                    folderItem is not null)
                {
                    dialog.SetFolder(folderItem);
                }
            }

            IntPtr ownerHandle = new WindowInteropHelper(owner).Handle;
            int showHr = dialog.Show(ownerHandle);
            if (showHr == HrCancelled)
            {
                return null;
            }

            Marshal.ThrowExceptionForHR(showHr);
            Marshal.ThrowExceptionForHR(dialog.GetResult(out resultItem));
            Marshal.ThrowExceptionForHR(resultItem.GetDisplayName(SigdnFileSysPath, out string path));

            if (filters.Count > 0 && dialog.GetFileTypeIndex(out uint chosenIndex) == 0 &&
                chosenIndex >= 1 && chosenIndex <= filters.Count)
            {
                filterIndex = (int)chosenIndex;
            }

            if (filters.Count > 0 && string.IsNullOrEmpty(Path.GetExtension(path)))
            {
                string ext = filters[filterIndex - 1].Extension;
                if (!string.IsNullOrEmpty(ext))
                {
                    path += ext.StartsWith('.') ? ext : "." + ext;
                }
            }

            return path;
        }
        finally
        {
            if (resultItem is not null)
            {
                Marshal.ReleaseComObject(resultItem);
            }
            if (folderItem is not null)
            {
                Marshal.ReleaseComObject(folderItem);
            }
            Marshal.ReleaseComObject(dialog);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ComDlgFilterSpec
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string Name;
        [MarshalAs(UnmanagedType.LPWStr)] public string Spec;
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("42F85136-DB7E-439C-85F1-E4075D135FC8")]
    private interface IFileDialog
    {
        [PreserveSig] int Show(IntPtr hwndOwner);
        [PreserveSig] int SetFileTypes(uint cFileTypes, [MarshalAs(UnmanagedType.LPArray)] ComDlgFilterSpec[] rgFilterSpec);
        [PreserveSig] int SetFileTypeIndex(uint iFileType);
        [PreserveSig] int GetFileTypeIndex(out uint piFileType);
        [PreserveSig] int Advise(IntPtr pfde, out uint pdwCookie);
        [PreserveSig] int Unadvise(uint dwCookie);
        [PreserveSig] int SetOptions(uint fos);
        [PreserveSig] int GetOptions(out uint pfos);
        [PreserveSig] int SetDefaultFolder(IShellItem psi);
        [PreserveSig] int SetFolder(IShellItem psi);
        [PreserveSig] int GetFolder(out IShellItem ppsi);
        [PreserveSig] int GetCurrentSelection(out IShellItem ppsi);
        [PreserveSig] int SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        [PreserveSig] int GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
        [PreserveSig] int SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        [PreserveSig] int SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
        [PreserveSig] int SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        [PreserveSig] int GetResult(out IShellItem ppsi);
        [PreserveSig] int AddPlace(IShellItem psi, int alignment);
        [PreserveSig] int SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        [PreserveSig] int Close(int hr);
        [PreserveSig] int SetClientGuid(ref Guid guid);
        [PreserveSig] int ClearClientData();
        [PreserveSig] int SetFilter(IntPtr pFilter);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IShellItem ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IFileDialog dialog);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem item);
}
