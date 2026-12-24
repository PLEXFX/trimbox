using System.Text.Json;

namespace ScreenboxTrim;

/// <summary>Reads and writes settings.json without working out the class layout on every launch.</summary>
[System.Text.Json.Serialization.JsonSourceGenerationOptions(WriteIndented = true)]
[System.Text.Json.Serialization.JsonSerializable(typeof(Settings))]
internal sealed partial class SettingsJson : System.Text.Json.Serialization.JsonSerializerContext { }

/// <summary>Small saved preferences: %LOCALAPPDATA%\Trimbox\settings.json</summary>
public sealed class Settings
{
    public int Volume { get; set; } = 100;
    public bool Muted { get; set; }
    public int CompressQuality { get; set; } = 50;

    // Saving
    /// <summary>Off (the default): a save writes "name (edited).ext" and keeps the original. On: the original goes to the Recycle Bin.</summary>
    public bool ReplaceOriginal { get; set; }
    /// <summary>Copies this app saved, mapped to the original they came from, so opening a copy can offer to delete the original.</summary>
    public Dictionary<string, string> Copies { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public void RememberCopy(string copy, string original)
    {
        Copies = PutNewest(Copies, copy, original, 100);
    }

    /// <summary>
    /// Puts <paramref name="key"/> last (newest) and keeps only the newest <paramref name="max"/>. A Dictionary only keeps
    /// the order things were added until something is removed (a removed slot is reused by the next add), so removing
    /// and re-adding could leave a just-used entry first and drop it as "oldest" (2026-12-09). A fresh dictionary built
    /// in order has no gaps, so its order is the real age order, here and in settings.json.
    /// </summary>
    internal static Dictionary<string, T> PutNewest<T>(Dictionary<string, T> items, string key, T value, int max, bool keep = true)
    {
        var rest = (items ?? new()).Where(kv => !string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)).ToList();
        int extra = keep ? 1 : 0;
        var fresh = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in rest.Skip(Math.Max(0, rest.Count + extra - max))) fresh[kv.Key] = kv.Value;
        if (keep) fresh[key] = value;
        return fresh;
    }
    /// <summary>Trim: the Snap button. On, dragged handles hold on their starting spot, the playhead and the ends of the video.</summary>
    public bool SnapOn { get; set; } = true;
    public int WindowWidth { get; set; } = 1100;
    public int WindowHeight { get; set; } = 700;
    public int WindowX { get; set; } = int.MinValue;
    public int WindowY { get; set; } = int.MinValue;

    // Playback
    public bool ResumePlayback { get; set; } = true;
    /// <summary>Old switch, kept only to read older settings files; PlayMode replaced it.</summary>
    public bool AutoPlayNext { get; set; } = true;
    /// <summary>What happens at the end of a video: "next" plays the next one in the folder, "one" repeats it, "off" stops.</summary>
    public string PlayMode { get; set; }
    /// <summary>Back from the player keeps the video playing in the bottom player; off pauses it there.</summary>
    public bool KeepPlayingInBar { get; set; } = true;
    /// <summary>Moving the mouse across a video card flips through a few of its frames.</summary>
    public bool HoverPreview { get; set; } = true;
    /// <summary>The last choice in the link box: "mp4" (save the video), "mp3" (save the sound) or "play" (play without saving).</summary>
    public string LinkSaveAs { get; set; } = "mp4";
    public float DefaultSpeed { get; set; } = 1f;
    /// <summary>Left and Right arrows: off skips 5 seconds, on steps ArrowFrames frames (Settings and the player's More menu share this).</summary>
    public bool ArrowStepFrames { get; set; }
    /// <summary>How many frames one arrow press steps when ArrowStepFrames is on (1 to 60).</summary>
    public int ArrowFrames { get; set; } = 1;
    /// <summary>Where each video was left, in milliseconds, newest last.</summary>
    public Dictionary<string, long> Positions { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Videos opened in this app, newest first (at most 30).</summary>
    public List<string> RecentlyPlayed { get; set; } = new();

    public void AddRecentlyPlayed(string path)
    {
        RecentlyPlayed ??= new();
        RecentlyPlayed.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentlyPlayed.Insert(0, path);
        if (RecentlyPlayed.Count > 30) RecentlyPlayed.RemoveRange(30, RecentlyPlayed.Count - 30);
    }

    // Subtitles stored in the video (or a .srt beside it). The CC button changes this too.
    public bool SubtitlesOn { get; set; }

    // Open screen; null means the Windows Videos folder
    public string RecommendedFolder { get; set; }
    public List<string> AdditionalVideoFolders { get; set; } = new();

    public string[] VideoLibraryRoots() => new[] { RecommendedFolderOrDefault }
        .Concat(AdditionalVideoFolders ?? new()).Where(path => !string.IsNullOrWhiteSpace(path))
        .Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public bool DefaultPlayerNoticeDismissed { get; set; }
    /// <summary>Crash reports (Telemetry.cs). Null = not asked yet, so it stays off.</summary>
    public bool? ShareReports { get; set; }
    public int UpdateMode { get; set; } = UpdatePolicy.Automatic;
    public DateTimeOffset NextUpdateCheckUtc { get; set; }
    public DateTimeOffset UpdateLimitedUntilUtc { get; set; }
    public string LatestUpdateNotes { get; set; }
    public string PendingUpdateNoticeVersion { get; set; }
    public string VerifiedUpdateSha256 { get; set; }
    public string VerifiedUpdateFileName { get; set; }

    internal static string LocalUpdateFeed() =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SCREENBOXTRIM_HOME")) &&
        Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_UPDATE_FEED") is { Length: > 0 } feed &&
        Path.IsPathFullyQualified(feed) && Directory.Exists(feed) ? feed : null;

    /// <summary>Checks the disk, so it can be slow on an offline network drive: not saved to settings.json, best read off the window's thread.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string RecommendedFolderOrDefault =>
        !string.IsNullOrEmpty(RecommendedFolder) && Directory.Exists(RecommendedFolder)
            ? RecommendedFolder
            : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);

    // Music page; null means the Windows Music folder
    public string MusicFolder { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string MusicFolderOrDefault =>
        !string.IsNullOrEmpty(MusicFolder) && Directory.Exists(MusicFolder)
            ? MusicFolder
            : Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);

    private static string FilePath => Path.Combine(App.DataDir, "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize(File.ReadAllText(FilePath), SettingsJson.Default.Settings) ?? new Settings();
                s.Positions = new Dictionary<string, long>(s.Positions ?? new(), StringComparer.OrdinalIgnoreCase);
                s.Copies = new Dictionary<string, string>(s.Copies ?? new(), StringComparer.OrdinalIgnoreCase);
                if (s.PlayMode is not ("next" or "one" or "off")) s.PlayMode = s.AutoPlayNext ? "next" : "off";
                return s;
            }
        }
        catch { }
        return new Settings { PlayMode = "next" };
    }

    public void RememberPosition(string path, long ms)
    {
        if (string.IsNullOrEmpty(path)) return;
        // Keep the most recent 200, newest last
        Positions = PutNewest(Positions, path, ms, 200, keep: ms > 0);
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(App.DataDir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, SettingsJson.Default.Settings));
            File.Move(tmp, FilePath, true);
        }
        catch { }
    }
}
