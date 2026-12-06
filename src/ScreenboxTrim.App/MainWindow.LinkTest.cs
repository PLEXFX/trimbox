using Microsoft.UI.Xaml;

namespace ScreenboxTrim;

// Test only (SCREENBOXTRIM_TEST_LINK=<url>, with SCREENBOXTRIM_DOWNLOADS=<throwaway folder>): downloads the link as
// MP4, then as MP3, the way "From a link..." does, and logs test.link.* lines: the saved names, that each opened in
// the player, that a file already in the folder with the same name was neither replaced nor deleted, and that no
// hidden work folder is left behind.
public sealed partial class MainWindow
{
    private void StartLinkTest()
    {
        string url = Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_LINK");
        if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SCREENBOXTRIM_DOWNLOADS"))) return;
        RoutedEventHandler loaded = null;
        loaded = async (_, _) =>
        {
            Root.Loaded -= loaded;
            try { await Task.Delay(1500); await RunLinkTestAsync(url); }
            catch (Exception ex) { App.Log("test.link", ex); }
        };
        Root.Loaded += loaded;
    }

    private async Task RunLinkTestAsync(string url)
    {
        string folder = DownloadsFolder();
        var before = Directory.GetFiles(folder).ToDictionary(f => f, f => new FileInfo(f).Length);
        foreach (bool audio in new[] { false, true })
        {
            await DownloadLinkAsync(url, audio);
            await Task.Delay(1500);
            App.Event("test.link." + (audio ? "mp3" : "mp4"), $"open={Path.GetFileName(_path)}; audio={_isAudio}; saving={_saving}");
        }
        bool kept = before.All(p => File.Exists(p.Key) && new FileInfo(p.Key).Length == p.Value);
        bool tidy = !Directory.GetDirectories(folder, ".screenbox-trim-download-*").Any();
        App.Event("test.link.files", $"kept={kept}; tidy={tidy}; files={string.Join(" | ", Directory.GetFiles(folder).Select(Path.GetFileName))}");
        App.Event("test.link.done", "ok");
    }
}
