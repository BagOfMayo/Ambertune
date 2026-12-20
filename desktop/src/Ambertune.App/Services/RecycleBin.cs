using System.IO;
using System.Runtime.InteropServices;
using Ambertune.Core;
using Ambertune.Core.Library;

namespace Ambertune.App.Services;

/// <summary>
/// Moves files to Windows' Recycle Bin, so a removal can be undone from there. Where a drive has no Recycle Bin (some
/// USB and network drives), Windows asks before deleting for good.
/// </summary>
public sealed class RecycleBin : IFileRecycler
{
    private const uint FoDelete = 0x0003;
    private const ushort FofSilent = 0x0004;
    private const ushort FofNoConfirmation = 0x0010;
    private const ushort FofAllowUndo = 0x0040;
    private const ushort FofNoErrorUi = 0x0400;
    private const ushort FofWantNukeWarning = 0x4000;

    public void Recycle(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("the file isn't there any more", path);
        }

        ToRecycleBin(path, () => File.Exists(path));
    }

    /// <summary>Moves a folder, with everything in it, to the Recycle Bin.</summary>
    public void RecycleFolder(string path)
    {
        if (!Directory.Exists(path))
        {
            throw new DirectoryNotFoundException("the folder isn't there any more");
        }

        ToRecycleBin(path, () => Directory.Exists(path));
    }

    private static void ToRecycleBin(string path, Func<bool> stillThere)
    {
        var operation = new ShFileOpStruct
        {
            wFunc = FoDelete,
            pFrom = path + "\0\0",
            fFlags = FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUi | FofWantNukeWarning,
        };
        var result = SHFileOperation(ref operation);
        if (result != 0 || operation.fAnyOperationsAborted || stillThere())
        {
            Log.Warn($"Moving '{path}' to the Recycle Bin failed (code {result}, aborted {operation.fAnyOperationsAborted}).");
            throw new IOException(result switch
            {
                0 when operation.fAnyOperationsAborted => "it was cancelled",
                0x20 or 0x78 => "the file is in use by another program",
                0x05 or 0x13 => "Windows doesn't allow it (the file or its folder is read-only, or access is denied)",
                _ => $"Windows couldn't move it to the Recycle Bin (error {result})",
            });
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStruct
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref ShFileOpStruct fileOp);
}
