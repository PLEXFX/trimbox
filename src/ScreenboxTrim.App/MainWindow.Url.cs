using System.Diagnostics;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ScreenboxTrim;

// "From a link..." (the Home Open menu, or Ctrl+V on Home; Thomas, 2026-12-05, Spec v11): a web address is saved
// to Downloads as a video (MP4) or as sound only (MP3) with yt-dlp, then opened in the player, ready to trim or
// compress. "Just play it" keeps the older behaviour: LibVLC plays the address with nothing saved, and since it is
// not a file on this PC there is no Trim, Compress, resume point, Recent entry or folder neighbours for it.
//
// yt-dlp ships in the tools folder beside ffmpeg (tools\yt-dlp.exe, git-ignored, from github.com/yt-dlp/yt-dlp).
// Its pieces are written to a hidden folder inside Downloads first, so a cancelled or failed download leaves nothing.
public sealed partial class MainWindow
{
    /// <summary>True for a web address LibVLC can open (not a path on this PC).</summary>
    internal static bool IsUrl(string path) =>
        !string.IsNullOrEmpty(path) && Uri.TryCreate(path, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https" or "rtsp" or "rtmp" or "mms" or "mmsh";

    /// <summary>A web page address yt-dlp can be given (http or https only).</summary>
    private static bool IsWebLink(string text) =>
        !string.IsNullOrEmpty(text) && Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    private static string YtDlpPath()
    {
        foreach (var dir in new[] { Path.Combine(AppContext.BaseDirectory, "tools"), AppContext.BaseDirectory })
        {
            var exe = Path.Combine(dir, "yt-dlp.exe");
            if (File.Exists(exe)) return exe;
        }
        return null;
    }

    private static string DownloadsFolder()
    {
        // Test only: a throwaway folder in place of Downloads
        if (Environment.GetEnvironmentVariable("SCREENBOXTRIM_DOWNLOADS") is { Length: > 0 } testFolder) return testFolder;
        try
        {
            // The real Downloads folder, even when Thomas moved it to another drive
            if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out var path) == 0 && Directory.Exists(path))
                return path;
        }
        catch { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStruct)] Guid id,
        uint flags, IntPtr token, out string path);

    /// <summary>Ctrl+V on Home: only a web link on the clipboard opens the link box (anything else is ignored).</summary>
    private async Task PasteLinkAsync()
    {
        string text = await ClipboardTextAsync();
        if (IsWebLink(text)) await PickUrlAsync(text);
    }

    private static async Task<string> ClipboardTextAsync()
    {
        try
        {
            var data = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            if (data.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
                return (await data.GetTextAsync())?.Trim();
        }
        catch { }
        return null;
    }

    private bool _linkBoxOpen;

    private async Task PickUrlAsync(string link = null)
    {
        if (_linkBoxOpen || _saving) return;
        // A web address already on the clipboard is filled in, like pasting
        link ??= await ClipboardTextAsync();
        var box = new TextBox { PlaceholderText = "https://", MinWidth = 420, AcceptsReturn = false };
        if (IsUrl(link)) { box.Text = link; box.SelectAll(); }
        bool canSave = YtDlpPath() != null;
        var video = new RadioButton { Content = "Save the video (MP4)", Tag = "mp4", IsEnabled = canSave };
        var sound = new RadioButton { Content = "Save the sound only (MP3)", Tag = "mp3", IsEnabled = canSave };
        var play = new RadioButton { Content = "Just play it, without saving", Tag = "play" };
        var choices = new RadioButtons { Items = { video, sound, play } };
        string last = canSave ? _settings.LinkSaveAs : "play";
        choices.SelectedItem = last == "mp3" ? sound : last == "play" ? play : video;
        var where = new TextBlock
        {
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            TextWrapping = TextWrapping.Wrap, MaxWidth = 420,
            Text = canSave ? "Saved to your Downloads folder, then opened here." : "Saving needs yt-dlp.exe in the app's tools folder.",
        };
        var content = new StackPanel { Spacing = 16, Children = { box, choices, where } };
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = "Open a link",
            Content = content,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = ElementTheme.Dark,
        };
        string Choice() => (choices.SelectedItem as RadioButton)?.Tag as string ?? "mp4";
        void Refresh()
        {
            string choice = Choice();
            dialog.PrimaryButtonText = choice == "play" ? "Play" : "Download";
            dialog.IsPrimaryButtonEnabled = choice == "play" ? IsUrl(box.Text.Trim()) : IsWebLink(box.Text.Trim());
        }
        box.TextChanged += (_, _) => Refresh();
        choices.SelectionChanged += (_, _) => Refresh();
        Refresh();
        dialog.Opened += (_, _) => box.Focus(FocusState.Programmatic);
        _linkBoxOpen = true;
        ContentDialogResult result;
        try { result = await dialog.ShowAsync(); }
        finally { _linkBoxOpen = false; }
        if (result != ContentDialogResult.Primary) return;
        string url = box.Text.Trim();
        string what = Choice();
        if (canSave) { _settings.LinkSaveAs = what; SaveSettingsSoon(); }
        App.Event("open.url", $"{new Uri(url).Host}; {what}");
        if (what == "play") OpenFile(url);
        else await DownloadLinkAsync(url, audioOnly: what == "mp3");
    }

    /// <summary>
    /// Saves a link with yt-dlp into Downloads, showing the save card (progress, speed, Cancel), then opens the file.
    /// Only one save or download runs at a time.
    /// </summary>
    private async Task DownloadLinkAsync(string url, bool audioOnly)
    {
        string exe = YtDlpPath();
        if (exe == null || _tools == null || _saving) return;
        string downloads = DownloadsFolder();
        string temp = Path.Combine(downloads, ".screenbox-trim-download-" + Guid.NewGuid().ToString("N")[..8]);
        var args = new List<string>
        {
            "--ignore-config", "--no-playlist", "--no-mtime", "--newline", "--quiet", "--progress", "--no-warnings",
            "--encoding", "utf-8", "--windows-filenames",
            "--ffmpeg-location", Path.GetDirectoryName(_tools.Ffmpeg),
            // yt-dlp works only inside its own hidden folder. Pointed at Downloads itself, it reused a video already
            // there with the same name and, making an MP3, deleted it (found in a test, 2026-12-05). The app moves
            // the finished file into Downloads under a name that is not taken.
            "-P", temp,
            "-o", "%(title).150B.%(ext)s",
            "--progress-template", "download:PROG %(progress._percent_str)s|%(progress._speed_str)s",
            "--progress-template", "postprocess:POST %(progress.postprocessor)s",
            "--print", "after_move:FILE %(filepath)s",
        };
        if (audioOnly) args.AddRange(new[] { "-f", "ba/b", "-x", "--audio-format", "mp3", "--audio-quality", "0" });
        // H.264 and AAC first, so the file plays and cuts everywhere; anything else is put into an MP4 box
        else args.AddRange(new[] { "-f", "bv*+ba/b", "-S", "vcodec:h264,res,acodec:m4a", "--merge-output-format", "mp4", "--remux-video", "mp4" });
        args.Add("--");
        args.Add(url);

        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) start.ArgumentList.Add(a);
        start.Environment["PYTHONIOENCODING"] = "utf-8";

        _saving = true;
        var cts = new CancellationTokenSource();
        _saveCts = cts;
        SaveTitle.Text = audioOnly ? "Downloading the sound" : "Downloading the video";
        SaveBar.IsIndeterminate = true;
        SaveBar.Value = 0;
        SaveDetail.Text = "Finding the video...";
        SaveCancel.IsEnabled = true;
        ShowSaveCard(true);
        App.Context("Downloading a link");
        var watch = Stopwatch.StartNew();
        string saved = null;
        var errors = new StringBuilder();
        Process process = null;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException("yt-dlp did not start.");
            var proc = process;
            using var kill = cts.Token.Register(() => { try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { } });
            int part = 0;
            double lastPercent = 0;
            // yt-dlp writes its "finishing" steps (POST lines) and errors to stderr, progress and the file to stdout
            proc.ErrorDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                if (e.Data.StartsWith("POST "))
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!ReferenceEquals(_saveCts, cts)) return;
                        SaveBar.IsIndeterminate = true;
                        SaveDetail.Text = audioOnly ? "Making the MP3..." : "Putting the video together...";
                    });
                    return;
                }
                lock (errors) errors.AppendLine(e.Data);
            };
            proc.BeginErrorReadLine();
            string line;
            while ((line = await proc.StandardOutput.ReadLineAsync()) != null)
            {
                if (line.StartsWith("FILE ")) { saved = line[5..].Trim(); continue; }
                string text = line;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!ReferenceEquals(_saveCts, cts)) return;
                    if (text.StartsWith("PROG "))
                    {
                        var bits = text[5..].Split('|');
                        if (double.TryParse(bits[0].Trim().TrimEnd('%'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var pct))
                        {
                            // The video and its sound come down one after the other: say which part this is
                            if (pct + 20 < lastPercent) part++;
                            lastPercent = pct;
                            SaveBar.IsIndeterminate = false;
                            SaveBar.Value = Math.Clamp(pct / 100, 0, 1);
                            string speed = bits.Length > 1 ? bits[1].Trim() : "";
                            string label = !audioOnly && part > 0 ? "Sound " : "";
                            SaveDetail.Text = speed.Length > 0 && speed != "Unknown B/s" && speed != "N/A"
                                ? $"{label}{pct:0}%  ·  {speed.Replace("MiB", "MB").Replace("KiB", "KB")}"
                                : $"{label}{pct:0}%";
                        }
                    }
                });
            }
            await proc.WaitForExitAsync();
            cts.Token.ThrowIfCancellationRequested();
            if (proc.ExitCode != 0 || saved == null || !File.Exists(saved))
            {
                string message;
                lock (errors) message = errors.ToString();
                throw new InvalidOperationException(DescribeDownloadError(message));
            }
            // Into Downloads under a free name ("Name (2).mp4" when "Name.mp4" is already there); never replaces a file
            string finalPath = FreeName(downloads, Path.GetFileName(saved));
            await Task.Run(() => File.Move(saved, finalPath));
            saved = finalPath;
            App.Event("download.complete", $"elapsedMs={watch.ElapsedMilliseconds}; bytes={new FileInfo(saved).Length}; audio={audioOnly}");
        }
        catch (OperationCanceledException)
        {
            saved = null;
            App.Event("download.cancel", $"elapsedMs={watch.ElapsedMilliseconds}");
            ShowToast("Download cancelled.");
        }
        catch (Exception ex)
        {
            saved = null;
            App.Log("download", ex);
            ShowToast(cts.IsCancellationRequested ? "Download cancelled." : ex.Message, seconds: 8);
        }
        finally
        {
            try { if (process != null && !process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            process?.Dispose();
            // Pieces of a cancelled or failed download
            try { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); } catch { }
            if (ReferenceEquals(_saveCts, cts)) _saveCts = null;
            cts.Dispose();
            _saving = false;
            ShowSaveCard(false);
            RestartIdle();
        }
        if (saved == null) return;
        Telemetry.Track("downloaded", new() { ["format"] = audioOnly ? "mp3" : "mp4" }); // never the link
        OpenFile(saved);
        ShowToast($"Saved to Downloads: {Path.GetFileName(saved)}", "Show", () =>
        {
            Process.Start("explorer.exe", "/select,\"" + saved + "\"");
            return Task.CompletedTask;
        }, seconds: 8, glyph: "");
    }

    /// <summary>A path in <paramref name="folder"/> for <paramref name="name"/> that no file has yet.</summary>
    internal static string FreeName(string folder, string name)
    {
        string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
        string path = Path.Combine(folder, name);
        for (int n = 2; File.Exists(path); n++) path = Path.Combine(folder, $"{stem} ({n}){ext}");
        return path;
    }

    /// <summary>yt-dlp's error, in plain words where the reason is a common one.</summary>
    private static string DescribeDownloadError(string stderr)
    {
        string error = stderr.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("ERROR:")) ?? "";
        string lower = error.ToLowerInvariant();
        if (lower.Contains("unsupported url")) return "That link is not a video this can download.";
        if (lower.Contains("private") || lower.Contains("sign in") || lower.Contains("login")) return "That video needs a sign-in, so it cannot be downloaded.";
        if (lower.Contains("404")) return "That page was not found. Check the link.";
        if (lower.Contains("getaddrinfo") || lower.Contains("timed out") || lower.Contains("connection")) return "Could not reach that page. Check the internet connection.";
        if (error.Length == 0) return "The download did not finish.";
        error = error["ERROR:".Length..].Trim();
        return "Could not download: " + (error.Length > 140 ? error[..140] + "..." : error);
    }
}
