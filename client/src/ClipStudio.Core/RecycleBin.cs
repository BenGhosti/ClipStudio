using System.Runtime.InteropServices;

namespace ClipStudio.Core;

/// <summary>Sends local files to the Windows Recycle Bin instead of deleting them permanently.</summary>
public static class RecycleBin
{
    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT fileOp);

    /// <summary>
    /// Moves a file to the Recycle Bin. Returns true when the file is gone (recycled); false when it could not be
    /// recycled (e.g. Recycle Bin disabled or network path without recycle support).
    /// </summary>
    public static bool TrySend(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return true;
        try
        {
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                // pFrom needs a double-null terminator; marshalling appends one, so add one more.
                pFrom = path + "\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI
            };
            int result = SHFileOperation(ref op);
            return result == 0 && op.fAnyOperationsAborted == 0 && !File.Exists(path);
        }
        catch (Exception ex)
        {
            Log.Warn("Recycle Bin delete failed: " + path, ex);
            return false;
        }
    }
}
