using System.Runtime.InteropServices;

namespace ScreenboxTrim;

/// <summary>The videos in a file's folder, in the order Explorer shows them, for Previous and Next.</summary>
public static class MediaFolder
{
    public static readonly string[] VideoExtensions =
        { ".mp4", ".mkv", ".mov", ".avi", ".webm", ".m4v", ".wmv", ".flv", ".mpg", ".mpeg", ".ts", ".m2ts", ".3gp" };

    public static bool IsVideo(string path) =>
        VideoExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string a, string b);

    public static List<string> Siblings(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (dir == null) return new List<string> { path };
            var files = Directory.EnumerateFiles(dir)
                .Where(f => IsVideo(f) && !Path.GetFileName(f).StartsWith('.'))
                .ToList();
            files.Sort((a, b) => StrCmpLogicalW(Path.GetFileName(a), Path.GetFileName(b)));
            return files;
        }
        catch { return new List<string> { path }; }
    }

    public static string Neighbour(string path, int step)
    {
        var list = Siblings(path);
        int i = list.FindIndex(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return null;
        int j = i + step;
        return j >= 0 && j < list.Count ? list[j] : null;
    }

    public static string FormatTime(double seconds)
    {
        if (seconds < 0 || double.IsNaN(seconds)) seconds = 0;
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    public static string FormatSize(long bytes)
    {
        if (bytes >= 1_000_000_000) return (bytes / 1e9).ToString("0.0") + " GB";
        if (bytes >= 1_000_000) return (bytes / 1e6).ToString("0.#") + " MB";
        return (bytes / 1e3).ToString("0") + " KB";
    }
}
