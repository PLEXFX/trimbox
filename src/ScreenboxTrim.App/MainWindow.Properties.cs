using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ScreenboxTrim.Engine;

namespace ScreenboxTrim;

// Properties (Thomas, 2026-12-09): right-clicking a video card, right-clicking the playing video, or the play bar's
// 3 dots shows a video's details in one dialog: where it is, size, length, picture size, frame rate, codecs, dates.
public sealed partial class MainWindow
{
    private MenuFlyoutItem PropertiesItem(Func<string> path)
    {
        var item = new MenuFlyoutItem { Text = "Properties", Icon = new FontIcon { Glyph = "" } };
        item.Click += async (_, _) => { var p = path(); if (p != null) await ShowPropertiesAsync(p); };
        return item;
    }

    private async Task ShowPropertiesAsync(string path)
    {
        if (Root.XamlRoot == null) return;
        App.Event("properties.open", Path.GetExtension(path));
        bool url = IsUrl(path);
        var file = url ? null : new FileInfo(path);
        if (file != null && !file.Exists) { ShowToast("This file is no longer there."); return; }

        // Details from ffprobe. The open video's are already known; another file is read now (a short wait at most).
        MediaInfo info = string.Equals(path, _path, StringComparison.OrdinalIgnoreCase) ? _info : null;
        if (info == null && _tools != null && !url)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                info = await _tools.ProbeAsync(path, cts.Token);
            }
            catch (Exception ex) { App.Log("properties probe", ex); }
        }

        var rows = new List<(string Label, string Value)>();
        if (file != null)
        {
            rows.Add(("Location", file.DirectoryName));
            rows.Add(("Size", MediaFolder.FormatSize(file.Length)));
        }
        else rows.Add(("Address", path));
        if (info is { Duration: > 0 }) rows.Add(("Length", MediaFolder.FormatTime(info.Duration)));
        if (info is { Width: > 0, Height: > 0 }) rows.Add(("Picture", $"{info.Width} × {info.Height}"));
        if (info is { FrameRate: > 0 }) rows.Add(("Frame rate", $"{info.FrameRate:0.##} fps"));
        if (!string.IsNullOrEmpty(info?.VideoCodec) && info.Width > 0) rows.Add(("Video", CodecName(info.VideoCodec)));
        if (info is { AudioCodecs.Count: > 0 })
            rows.Add(("Audio", string.Join(", ", info.AudioCodecs.Select(CodecName).Distinct()) + (info.AudioCodecs.Count > 1 ? $" ({info.AudioCodecs.Count} tracks)" : "")));
        else if (info != null) rows.Add(("Audio", "None"));
        long bytes = file?.Length ?? info?.SizeBytes ?? 0;
        if (info is { Duration: > 0 } && bytes > 0) rows.Add(("Bit rate", $"{bytes * 8 / info.Duration / 1_000_000:0.0} Mbps"));
        if (info is { SubtitleCodecs.Count: > 0 }) rows.Add(("Subtitles", info.SubtitleCodecs.Count == 1 ? "1 track" : $"{info.SubtitleCodecs.Count} tracks"));
        if (info is { Chapters.Count: > 0 }) rows.Add(("Chapters", info.Chapters.Count.ToString()));
        if (file != null)
        {
            rows.Add(("Created", file.CreationTime.ToString("MMM d, yyyy  h:mm tt")));
            rows.Add(("Modified", file.LastWriteTime.ToString("MMM d, yyyy  h:mm tt")));
        }

        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = new TextBlock { Text = url ? "Properties" : Path.GetFileName(path), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 440 },
            Content = BuildPropertiesGrid(rows),
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ElementTheme.Dark,
        };
        if (file != null)
        {
            dialog.SecondaryButtonText = "Show in File Explorer";
            dialog.SecondaryButtonClick += (_, _) => System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\"");
        }
        _propertiesOpen = dialog;
        try { await ShowLitDialogAsync(dialog); }
        finally { _propertiesOpen = null; }
    }

    private ContentDialog _propertiesOpen;

    /// <summary>Two columns: quiet labels on the left, the values (selectable, so a path can be copied) on the right.</summary>
    private static Grid BuildPropertiesGrid(List<(string Label, string Value)> rows)
    {
        var grid = new Grid { ColumnSpacing = 20, RowSpacing = 10, MinWidth = 380 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var secondary = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        for (int i = 0; i < rows.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            // A little more room before the dates, so they read as their own group
            var top = rows[i].Label == "Created" ? new Thickness(0, 8, 0, 0) : new Thickness(0);
            var label = new TextBlock { Text = rows[i].Label, Foreground = secondary, Margin = top };
            var value = new TextBlock
            {
                Text = rows[i].Value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Margin = top,
            };
            Grid.SetRow(label, i); Grid.SetRow(value, i); Grid.SetColumn(value, 1);
            grid.Children.Add(label); grid.Children.Add(value);
        }
        return grid;
    }

    /// <summary>ffprobe's codec names in the words people see elsewhere ("h264" is "H.264").</summary>
    private static string CodecName(string codec) => codec switch
    {
        "h264" => "H.264",
        "hevc" => "H.265 (HEVC)",
        "av1" => "AV1",
        "vp9" => "VP9",
        "vp8" => "VP8",
        "mpeg4" => "MPEG-4",
        "mpeg2video" => "MPEG-2",
        "prores" => "ProRes",
        "wmv2" or "wmv3" => "Windows Media Video",
        "aac" => "AAC",
        "mp3" => "MP3",
        "opus" => "Opus",
        "vorbis" => "Vorbis",
        "flac" => "FLAC",
        "ac3" => "Dolby Digital",
        "eac3" => "Dolby Digital Plus",
        "alac" => "Apple Lossless",
        "wmav2" or "wmapro" => "Windows Media Audio",
        _ when codec.StartsWith("pcm_") => "PCM (uncompressed)",
        _ => codec.ToUpperInvariant(),
    };
}
