using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ScreenboxTrim.Engine;

/// <summary>How a save treats the original. Copy is the default: the original is never touched.</summary>
public enum SaveMode { Copy, Replace, ReplacePermanently }

/// <summary>Whether a file can go to the Recycle Bin. Anything but Ok means deleting it would be permanent.</summary>
public enum BinCheck { Ok, NoBin, TooBig }

/// <summary>The Recycle Bin cannot take this file, so moving it there would delete it for good. Nothing was deleted.</summary>
public sealed class RecycleBinUnavailableException(BinCheck reason) : IOException(reason == BinCheck.TooBig
    ? "This file is too big for the Recycle Bin, so it was not deleted."
    : "This drive has no Recycle Bin, so the file was not deleted.")
{
    public BinCheck Reason { get; } = reason;
}

/// <summary>What a save did, so it can be undone. With Copy, <see cref="NewPath"/> is the copy and the original is untouched.</summary>
public sealed record SwapResult(string OriginalPath, string NewPath, long OldSize, long NewSize, SaveMode Mode = SaveMode.Replace)
{
    public bool CanUndo => Mode != SaveMode.ReplacePermanently;
}

/// <summary>Replaces a file with a new one: the old file goes to the Recycle Bin, the new one takes its place.</summary>
public static class FileSwap
{
    /// <summary>
    /// The new file ends up at <paramref name="targetPath"/>. If the target already exists it is recycled first.
    /// With <paramref name="permanent"/> the original is deleted outright (the caller asked first; it cannot be undone).
    /// </summary>
    public static SwapResult Replace(string originalPath, string newFile, string? targetPath = null, bool permanent = false)
    {
        targetPath ??= originalPath;
        long oldSize = new FileInfo(originalPath).Length;
        long newSize = new FileInfo(newFile).Length;

        if (permanent)
        {
            bool sameName = string.Equals(targetPath, originalPath, StringComparison.OrdinalIgnoreCase);
            if (File.Exists(targetPath) && !sameName)
                throw new IOException("A file with that name is already in this folder.");
            // The new file goes into place first, so a failed step never leaves neither file (2026-12-09).
            // Same name: one replacing move. New name: move, then delete the original.
            File.Move(newFile, targetPath, overwrite: sameName);
            if (!sameName) File.Delete(originalPath);
            return new SwapResult(originalPath, targetPath, oldSize, newSize, SaveMode.ReplacePermanently);
        }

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
        return new SwapResult(originalPath, targetPath, oldSize, newSize, SaveMode.Replace);
    }

    /// <summary>Copy: removes the copy. Replace: removes the new file and brings the original back from the Recycle Bin.</summary>
    public static void Undo(SwapResult swap)
    {
        if (!swap.CanUndo) throw new InvalidOperationException("The original was deleted for good, so this cannot be undone.");
        // Removing a copy whose original is gone would leave nothing at all
        if (swap.Mode == SaveMode.Copy && !File.Exists(swap.OriginalPath))
            throw new InvalidOperationException("The original is gone, so the copy was kept.");
        // The new file may share the original's path (same name); recycle-free delete is fine, it is our own output.
        if (File.Exists(swap.NewPath)) File.Delete(swap.NewPath);
        if (swap.Mode == SaveMode.Replace) RestoreFromRecycleBin(swap.OriginalPath);
    }

    /// <summary>
    /// "clip.mp4" becomes "clip (edited).mp4"; if that is taken, "clip (edited 2).mp4" and so on.
    /// A copy of a copy keeps one suffix: "clip (edited).mp4" becomes "clip (edited 2).mp4".
    /// </summary>
    public static string CopyName(string source, string? extension = null, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        string dir = Path.GetDirectoryName(source)!;
        string ext = extension ?? Path.GetExtension(source);
        string stem = System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(source), @" \(edited(?: \d+)?\)$", "");
        for (int n = 1; ; n++)
        {
            string name = n == 1 ? $"{stem} (edited){ext}" : $"{stem} (edited {n}){ext}";
            string path = Path.Combine(dir, name);
            if (!string.Equals(path, source, StringComparison.OrdinalIgnoreCase) && !exists(path)) return path;
        }
    }

    // ---------- Recycle Bin ----------

    /// <summary>
    /// Works out, before anything is deleted, whether this file would really go to the Recycle Bin. USB sticks,
    /// network drives, drives with the Bin turned off, and files bigger than the Bin's size limit are deleted for good.
    /// </summary>
    public static BinCheck CheckRecycleBin(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            string? root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return BinCheck.NoBin;
            var drive = new DriveInfo(root);
            if (drive.DriveType != DriveType.Fixed) return BinCheck.NoBin;

            long sizeMb = File.Exists(full) ? new FileInfo(full).Length / (1024 * 1024) : 0;
            long? maxMb = null;
            var name = new StringBuilder(64);
            if (GetVolumeNameForVolumeMountPoint(root, name, (uint)name.Capacity))
            {
                // "\\?\Volume{guid}\" -> "{guid}"
                var m = System.Text.RegularExpressions.Regex.Match(name.ToString(), @"\{[0-9A-Fa-f-]+\}");
                if (m.Success)
                {
                    using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + m.Value);
                    if (key?.GetValue("NukeOnDelete") is int nuke && nuke != 0) return BinCheck.NoBin;
                    if (key?.GetValue("MaxCapacity") is int cap) maxMb = cap;
                }
            }
            // Without a stored limit Windows uses a share of the drive; 5% is the smallest it picks, so this errs safe.
            maxMb ??= drive.TotalSize / (1024 * 1024) / 20;
            return sizeMb >= maxMb ? BinCheck.TooBig : BinCheck.Ok;
        }
        catch
        {
            // If we cannot tell, assume the worst so nothing is ever deleted silently.
            return BinCheck.NoBin;
        }
    }

    /// <summary>Moves a file to the Recycle Bin. Throws <see cref="RecycleBinUnavailableException"/> instead of deleting it for good.</summary>
    public static void MoveToRecycleBin(string path)
    {
        var check = CheckRecycleBin(path);
        if (check != BinCheck.Ok) throw new RecycleBinUnavailableException(check);
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = path + "\0\0",
            // FOF_WANTNUKEWARNING is the backstop: if Windows would still destroy the file, it asks instead of doing it silently.
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT | FOF_WANTNUKEWARNING,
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
            // Explorer can show names without their extension, so "clip" may be clip.mp4 or clip.mov. The item's own
            // file inside the Bin ($R....mp4) keeps the real extension: check it so Undo never restores the wrong one.
            if (!string.Equals(itemName, name, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(itemName, stem, StringComparison.OrdinalIgnoreCase)) continue;
                string inBin = "";
                try { inBin = Convert.ToString(item.Path) ?? ""; } catch { }
                if (!string.Equals(Path.GetExtension(inBin), Path.GetExtension(originalPath), StringComparison.OrdinalIgnoreCase)) continue;
            }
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
    private const ushort FOF_WANTNUKEWARNING = 0x4000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string lpszVolumeMountPoint, StringBuilder lpszVolumeName, uint cchBufferLength);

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
