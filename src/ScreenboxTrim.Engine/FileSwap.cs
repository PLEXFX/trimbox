using System.Runtime.InteropServices;

namespace ScreenboxTrim.Engine;

/// <summary>What a replace did, so it can be undone.</summary>
public sealed record SwapResult(string OriginalPath, string NewPath, long OldSize, long NewSize);

/// <summary>Replaces a file with a new one: the old file goes to the Recycle Bin, the new one takes its place.</summary>
public static class FileSwap
{
    /// <summary>The new file ends up at <paramref name="targetPath"/>. If the target already exists it is recycled first.</summary>
    public static SwapResult Replace(string originalPath, string newFile, string? targetPath = null)
    {
        targetPath ??= originalPath;
        long oldSize = new FileInfo(originalPath).Length;
        long newSize = new FileInfo(newFile).Length;

        MoveToRecycleBin(originalPath);
        try
        {
            if (File.Exists(targetPath)) MoveToRecycleBin(targetPath);
            File.Move(newFile, targetPath);
        }
        catch
        {
            // Put the original back so a failed swap never loses it.
            try { RestoreFromRecycleBin(originalPath); } catch { }
            throw;
        }
        return new SwapResult(originalPath, targetPath, oldSize, newSize);
    }

    /// <summary>Removes the new file and brings the original back from the Recycle Bin.</summary>
    public static void Undo(SwapResult swap)
    {
        // The new file may share the original's path (same name); recycle-free delete is fine, it is our own output.
        if (File.Exists(swap.NewPath)) File.Delete(swap.NewPath);
        RestoreFromRecycleBin(swap.OriginalPath);
    }

    // ---------- Recycle Bin ----------

    public static void MoveToRecycleBin(string path)
    {
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = path + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT,
        };
        int rc = SHFileOperation(ref op);
        if (rc != 0 || op.fAnyOperationsAborted)
            throw new IOException($"Could not move the file to the Recycle Bin (code {rc}).");
        if (File.Exists(path)) throw new IOException("The file is still there after moving it to the Recycle Bin.");
    }

    /// <summary>Restores the most recently deleted item that came from this exact path.</summary>
    public static void RestoreFromRecycleBin(string originalPath)
    {
        var type = Type.GetTypeFromProgID("Shell.Application") ?? throw new InvalidOperationException("Shell is not available.");
        dynamic shell = Activator.CreateInstance(type)!;
        dynamic bin = shell.Namespace(10); // ssfBITBUCKET
        string dir = Path.GetDirectoryName(originalPath)!;
        string name = Path.GetFileName(originalPath);
        string stem = Path.GetFileNameWithoutExtension(originalPath);

        dynamic? best = null;
        DateTime bestTime = DateTime.MinValue;
        foreach (dynamic item in bin.Items())
        {
            string from = Convert.ToString(item.ExtendedProperty("System.Recycle.DeletedFrom")) ?? "";
            string itemName = Convert.ToString(item.Name) ?? "";
            if (!string.Equals(from.TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.Equals(itemName, name, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(itemName, stem, StringComparison.OrdinalIgnoreCase)) continue;
            DateTime when = DateTime.MinValue;
            try { when = Convert.ToDateTime(item.ExtendedProperty("System.Recycle.DateDeleted")); } catch { }
            if (best == null || when >= bestTime) { best = item; bestTime = when; }
        }
        if (best == null) throw new FileNotFoundException("The original was not found in the Recycle Bin.");
        best.InvokeVerb("undelete");
        // The verb runs asynchronously inside Explorer; wait until the file is back.
        for (int i = 0; i < 100 && !File.Exists(originalPath); i++) Thread.Sleep(50);
        if (!File.Exists(originalPath)) throw new IOException("Restoring from the Recycle Bin did not finish.");
    }

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 8)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);
}
