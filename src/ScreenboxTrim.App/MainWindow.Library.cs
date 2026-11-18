using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;
using ScreenboxTrim.Engine;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace ScreenboxTrim;

/// <summary>One video on the open screen. Shared by every card that shows it, so its thumbnail loads once.</summary>
public sealed class RecentVideo : INotifyPropertyChanged
{
    public string Path { get; init; }
    public string Title => System.IO.Path.GetFileNameWithoutExtension(Path);
    public string Folder => System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(Path) ?? "");
    public DateTime Modified { get; init; }
    public long Size { get; init; }
    private ImageSource _thumbnail;
    private double _duration;
    public ImageSource Thumbnail { get => _thumbnail; set { _thumbnail = value; Changed(nameof(Thumbnail)); } }
    /// <summary>Set once the thumbnail has been asked for, so a card scrolled into view twice loads it once.</summary>
    public bool ThumbnailRequested { get; set; }
    public double DurationSeconds { get => _duration; set { _duration = value; Changed(nameof(DurationSeconds)); } }
    public event PropertyChangedEventHandler PropertyChanged;
    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

// Home (Continue watching, Recent, New) and Videos (every video, by folder), and deleting to the Recycle Bin.
public sealed partial class MainWindow
{
    // Screenbox's card (bold two-line title, length underneath, round play button on hover) with a 16:9 picture.
    // 232 wide is Screenbox's wide card; 4 px padding leaves a 224 x 126 thumbnail.
    private const double CardWidth = 232, CardThumbWidth = 224, CardThumbHeight = 126, CardHeight = 206;
    private int _recentGeneration;
    private RecentVideo _continue;

    private void WireLibrary()
    {
        ContinueResume.Click += (_, _) => { if (_continue != null) OpenFile(_continue.Path, poster: ContinueImage.Source); };
        ContinueThumbButton.Click += (_, _) => { if (_continue != null) OpenFile(_continue.Path, poster: ContinueImage.Source); };
        ContinueRestart.Click += (_, _) =>
        {
            if (_continue == null) return;
            _settings.RememberPosition(_continue.Path, 0);
            OpenFile(_continue.Path, poster: _continue.Thumbnail);
        };
        ContinueThumbButton.ContextFlyout = CardMenu(() => _continue);
        HomeScroll.SizeChanged += (_, _) => LayoutContinueCard();
    }

    // ---------- loading ----------

    private async void LoadRecent()
    {
        int generation = ++_recentGeneration;
        string folder = _settings.RecommendedFolderOrDefault;
        var played = (_settings.RecentlyPlayed ?? new()).ToList();
        var watch = Stopwatch.StartNew();
        List<FileInfo> files;
        List<FileInfo> playedFiles;
        try
        {
            (files, playedFiles) = await Task.Run(() =>
            {
                var found = new List<FileInfo>();
                if (Directory.Exists(folder))
                {
                    var options = new EnumerationOptions
                    {
                        RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true,
                        AttributesToSkip = System.IO.FileAttributes.Hidden | System.IO.FileAttributes.System,
                    };
                    found = Directory.EnumerateFiles(folder, "*", options)
                        .Where(MediaFolder.IsVideo)
                        .Select(f => new FileInfo(f))
                        .OrderByDescending(f => f.LastWriteTimeUtc)
                        .Take(MaxLibraryVideos)
                        .ToList();
                }
                var recent = played.Where(File.Exists).Select(p => new FileInfo(p)).ToList();
                return (found, recent);
            });
        }
        catch (Exception ex) { App.Log("recent", ex); files = new(); playedFiles = new(); }
        if (generation != _recentGeneration || _closing) return;
        App.Event("home.recent", $"elapsedMs={watch.ElapsedMilliseconds}; videos={files.Count}; played={playedFiles.Count}");

        var videos = new Dictionary<string, RecentVideo>(StringComparer.OrdinalIgnoreCase);
        // Cards reuse the same item (and its loaded thumbnail and length) across refreshes, so a refresh never
        // shows blank pictures that then pop back in. A changed file (new size or date) gets a fresh item.
        if (_videoCache.Count > 1500) _videoCache.Clear();
        RecentVideo Get(FileInfo f)
        {
            if (videos.TryGetValue(f.FullName, out var v)) return v;
            if (!_videoCache.TryGetValue(f.FullName, out v) || v.Size != f.Length || v.Modified != f.LastWriteTime)
                _videoCache[f.FullName] = v = new RecentVideo { Path = f.FullName, Modified = f.LastWriteTime, Size = f.Length };
            return videos[f.FullName] = v;
        }

        // Continue watching: the newest played video you stopped part way through
        var cont = playedFiles.FirstOrDefault(f => !string.Equals(f.FullName, _path, StringComparison.OrdinalIgnoreCase) && _settings.Positions.TryGetValue(f.FullName, out var ms) && ms > 0);
        _continue = cont != null ? Get(cont) : null;
        ShowContinueCard();

        // Home: Recent (what you played here) and New (newest files in the folder), like Screenbox's Recent
        string folderName = Path.GetFileName(folder.TrimEnd('\\'));
        HomeRows.Children.Clear();
        var played16 = playedFiles.Where(f => cont == null || !string.Equals(f.FullName, cont.FullName, StringComparison.OrdinalIgnoreCase)).Take(16).Select(Get).ToList();
        if (played16.Count > 0) HomeRows.Children.Add(BuildRow("Recent", null, played16));
        var newest = files.Take(12).Select(Get).ToList();
        if (newest.Count > 0) HomeRows.Children.Add(BuildRow("New in " + folderName, null, newest));

        HomeWelcome.Visibility = _continue == null && HomeRows.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HomeWelcomeText.Text = Directory.Exists(folder)
            ? "Open a video or song, or drop one anywhere in this window. Videos and songs you play show up here."
            : "Open a video or song, or drop one anywhere in this window. Your videos folder was not found, so pick one on the Videos page.";

        // Videos: every video, one group per folder, the most recently active folder first
        VideoGroups.Children.Clear();
        string root = Path.GetFullPath(folder).TrimEnd('\\');
        foreach (var group in files.GroupBy(f => f.DirectoryName ?? "", StringComparer.OrdinalIgnoreCase))
        {
            string dir = group.Key.TrimEnd('\\');
            string title = string.Equals(dir, root, StringComparison.OrdinalIgnoreCase) ? folderName : Path.GetFileName(dir);
            string parent = Path.GetDirectoryName(dir) ?? "";
            string where = string.Equals(dir, root, StringComparison.OrdinalIgnoreCase) || string.Equals(parent.TrimEnd('\\'), root, StringComparison.OrdinalIgnoreCase)
                ? "" : Path.GetFileName(parent) + "   ·   ";
            int n = group.Count();
            VideoGroups.Children.Add(BuildRow(title, where + (n == 1 ? "1 video" : n + " videos"), group.Select(Get).ToList()));
        }
        VideosCount.Text = files.Count == 0 ? "" : (files.Count >= MaxLibraryVideos ? "Newest " + files.Count : files.Count.ToString()) + (files.Count == 1 ? " video in " : " videos in ") + folder;
        VideosEmpty.Visibility = files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        VideosScroll.Visibility = files.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        VideosEmptyText.Text = Directory.Exists(folder)
            ? "Your video library doesn't contain any videos. Add the folder your videos are in."
            : "The videos folder is not there. Add the folder your videos are in.";

        // Thumbnails: the Continue card and Home first. Other cards load theirs when they scroll into view.
        if (_continue != null) _ = LoadContinueFrameAsync(_continue, generation);
        var order = new List<RecentVideo>();
        if (_continue != null) order.Add(_continue);
        order.AddRange(played16); order.AddRange(newest);
        foreach (var item in order.Distinct())
        {
            if (generation != _recentGeneration || _closing) return;
            if (item.ThumbnailRequested) continue;
            item.ThumbnailRequested = true;
            await LoadThumbnailAsync(item);
        }
    }

    private const int MaxLibraryVideos = 1000;
    private readonly Dictionary<string, RecentVideo> _videoCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim ThumbnailGate = new(4, 4);

    private static async Task LoadThumbnailAsync(RecentVideo item)
    {
        await ThumbnailGate.WaitAsync();
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(item.Path);
            using (var thumb = await file.GetThumbnailAsync(ThumbnailMode.VideosView, 320, ThumbnailOptions.ResizeThumbnail))
            {
                if (thumb != null && thumb.Type == ThumbnailType.Image && item.Thumbnail == null)
                {
                    var bmp = new BitmapImage();
                    await bmp.SetSourceAsync(thumb);
                    item.Thumbnail ??= bmp;
                }
            }
            var props = await file.Properties.GetVideoPropertiesAsync();
            if (props.Duration > TimeSpan.Zero) item.DurationSeconds = props.Duration.TotalSeconds;
        }
        catch (Exception ex) { App.Event("home.thumbnail_failed", ex.GetType().Name + ": " + ex.Message); }
        finally { ThumbnailGate.Release(); }
    }

    /// <summary>The Continue card shows the frame where you stopped, not the file's first frame.</summary>
    private async Task LoadContinueFrameAsync(RecentVideo item, int generation)
    {
        if (_tools == null || !_settings.Positions.TryGetValue(item.Path, out var ms)) return;
        try
        {
            var dir = Path.Combine(App.DataDir, "Previews");
            Directory.CreateDirectory(dir);
            foreach (var old in Directory.EnumerateFiles(dir, "continue-*.jpg")) try { File.Delete(old); } catch { }
            var output = Path.Combine(dir, $"continue-{Environment.TickCount64}.jpg");
            var psi = new ProcessStartInfo(_tools.Ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (var a in new[] { "-v", "error", "-nostdin", "-ss", (ms / 1000.0).ToString("0.###", CultureInfo.InvariantCulture), "-i", item.Path,
                                      "-frames:v", "1", "-vf", "scale=960:-2", "-q:v", "3", "-y", output }) psi.ArgumentList.Add(a);
            using var proc = Process.Start(psi);
            if (proc == null) return;
            _ = proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if (generation != _recentGeneration || _continue != item || !File.Exists(output)) return;
            ContinueImage.Source = new BitmapImage { UriSource = new Uri(output), DecodePixelWidth = 960 };
        }
        catch (Exception ex) { App.Event("home.continue_frame_failed", ex.GetType().Name + ": " + ex.Message); }
    }

    // ---------- Continue watching ----------

    private void ShowContinueCard()
    {
        var item = _continue;
        ContinueCard.Visibility = item == null ? Visibility.Collapsed : Visibility.Visible;
        if (item == null) return;
        ContinueName.Text = item.Title;
        ContinueImage.Source = null;
        UpdateContinueDetail();
        item.PropertyChanged += (_, e) =>
        {
            if (_continue != item) return;
            if (e.PropertyName == nameof(RecentVideo.Thumbnail) && ContinueImage.Source == null) ContinueImage.Source = item.Thumbnail;
            if (e.PropertyName == nameof(RecentVideo.DurationSeconds)) UpdateContinueDetail();
        };
        LayoutContinueCard();
    }

    private void UpdateContinueDetail()
    {
        var item = _continue;
        if (item == null) return;
        _settings.Positions.TryGetValue(item.Path, out var ms);
        double pos = ms / 1000.0;
        ContinueDetail.Text = (item.DurationSeconds > 0
            ? $"{MediaFolder.FormatTime(pos)} of {MediaFolder.FormatTime(item.DurationSeconds)}"
            : "Stopped at " + MediaFolder.FormatTime(pos)) + "   ·   " + item.Folder;
        ContinueProgress.Width = item.DurationSeconds > 0 ? ContinueThumbHost.Width * Math.Clamp(pos / item.DurationSeconds, 0, 1) : 0;
    }

    /// <summary>Wide windows: picture left, text right. Narrow: text under the picture.</summary>
    private void LayoutContinueCard()
    {
        double width = HomeScroll.ViewportWidth - 64;
        if (width <= 0) return;
        bool wide = width >= 820;
        double thumb = wide ? Math.Clamp(width * 0.42, 320, 480) : Math.Min(width, 480);
        ContinueThumbHost.Width = thumb;
        ContinueThumbHost.Height = Math.Round(thumb * 9 / 16);
        Grid.SetColumn(ContinueText, wide ? 1 : 0);
        Grid.SetRow(ContinueText, wide ? 0 : 1);
        UpdateContinueDetail();
    }

    // ---------- rows and cards ----------

    private FrameworkElement BuildRow(string title, string caption, List<RecentVideo> items)
    {
        var row = new StackPanel { Spacing = 8 };
        var header = new Grid { ColumnSpacing = 10 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], TextTrimming = TextTrimming.CharacterEllipsis });
        if (caption != null)
        {
            var c = new TextBlock { Text = caption, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4) };
            c.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
            Grid.SetColumn(c, 1); header.Children.Add(c);
        }

        // A wrapping, virtualized grid uses the page's single native vertical scroller.
        // Fixed card geometry keeps late thumbnails and duration badges from moving rows.
        var grid = new ItemsRepeater
        {
            ItemsSource = items,
            ItemTemplate = new VideoCardFactory(BuildCard),
            Layout = new UniformGridLayout
            {
                MinItemWidth = CardWidth, MinItemHeight = CardHeight,
                MinColumnSpacing = 8, MinRowSpacing = 8,
                ItemsJustification = UniformGridLayoutItemsJustification.Start,
                ItemsStretch = UniformGridLayoutItemsStretch.None,
            },
            Margin = new Thickness(-4, 0, -4, 0),
        };
        row.Children.Add(header);
        row.Children.Add(grid);
        return row;
    }

    private Button BuildCard(RecentVideo item)
    {
        var thumbHost = new Grid { Width = CardThumbWidth, Height = CardThumbHeight, CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x23, 0x23, 0x23)) };
        thumbHost.Children.Add(new FontIcon { Glyph = "", FontSize = 24, Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"] });
        var image = new Image { Stretch = Stretch.UniformToFill, Source = item.Thumbnail };
        thumbHost.Children.Add(image);
        var track = new Grid { VerticalAlignment = VerticalAlignment.Bottom, Height = 4, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x80, 0, 0, 0)), Visibility = Visibility.Collapsed };
        var progress = new Rectangle { HorizontalAlignment = HorizontalAlignment.Left, Fill = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] };
        track.Children.Add(progress);
        thumbHost.Children.Add(track);
        // Screenbox's round accent play button, shown while the pointer is over the card
        var playCircle = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Margin = new Thickness(8),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Background = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"], Opacity = 0, IsHitTestVisible = false,
            Child = new FontIcon { Glyph = "\uE768", FontSize = 16, Foreground = (Brush)Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"] },
        };
        if (_uiSettings.AnimationsEnabled) playCircle.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(100) };
        thumbHost.Children.Add(playCircle);

        var detail = new TextBlock
        {
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"],
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
        };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(detail, Microsoft.UI.Xaml.FontNumeralAlignment.Tabular);

        void ShowDuration()
        {
            string date = DescribeDate(item.Modified);
            detail.Text = item.DurationSeconds > 0 ? MediaFolder.FormatTime(item.DurationSeconds) + "   ·   " + date : date;
            if (item.DurationSeconds > 0 && _settings.Positions.TryGetValue(item.Path, out var ms) && ms > 0)
            {
                progress.Width = CardThumbWidth * Math.Clamp(ms / 1000.0 / item.DurationSeconds, 0, 1);
                track.Visibility = Visibility.Visible;
            }
            else track.Visibility = Visibility.Collapsed;
        }
        ShowDuration();
        PropertyChangedEventHandler changed = (_, e) =>
        {
            if (e.PropertyName == nameof(RecentVideo.Thumbnail)) image.Source = item.Thumbnail;
            else if (e.PropertyName == nameof(RecentVideo.DurationSeconds)) ShowDuration();
        };

        var title = new TextBlock
        {
            Text = item.Title, MaxLines = 2, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, LineHeight = 20,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        };
        var text = new StackPanel { Padding = new Thickness(4, 0, 4, 0) };
        text.Children.Add(title); text.Children.Add(detail);
        var content = new StackPanel { Width = CardWidth - 8, Spacing = 6 };
        content.Children.Add(thumbHost); content.Children.Add(text);

        var card = new Button
        {
            Content = content, Width = CardWidth, Height = CardHeight, Padding = new Thickness(4), CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Top,
        };
        card.PointerEntered += (_, _) => playCircle.Opacity = 1;
        card.PointerExited += (_, _) => playCircle.Opacity = 0;
        card.PointerCanceled += (_, _) => playCircle.Opacity = 0;
        card.Loaded += (_, _) =>
        {
            item.PropertyChanged -= changed;
            item.PropertyChanged += changed;
            image.Source = item.Thumbnail;
            ShowDuration();
            if (!item.ThumbnailRequested) { item.ThumbnailRequested = true; _ = LoadThumbnailAsync(item); }
        };
        card.Unloaded += (_, _) => item.PropertyChanged -= changed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, item.Title);
        ToolTipService.SetToolTip(card, item.Path);
        card.Click += (_, _) => OpenFile(item.Path, poster: item.Thumbnail);
        card.ContextFlyout = CardMenu(() => item);
        return card;
    }

    private MenuFlyout CardMenu(Func<RecentVideo> item)
    {
        var menu = new MenuFlyout();
        var play = new MenuFlyoutItem { Text = "Play", Icon = new FontIcon { Glyph = "" } };
        play.Click += (_, _) => { var v = item(); if (v != null) OpenFile(v.Path, poster: v.Thumbnail); };
        var reveal = new MenuFlyoutItem { Text = "Show in File Explorer", Icon = new FontIcon { Glyph = "" } };
        reveal.Click += (_, _) => { var v = item(); if (v != null) Process.Start("explorer.exe", "/select,\"" + v.Path + "\""); };
        var delete = new MenuFlyoutItem { Text = "Move to Recycle Bin", Icon = new FontIcon { Glyph = "" } };
        delete.Click += async (_, _) => { var v = item(); if (v != null) await DeleteVideoAsync(v.Path); };
        menu.Items.Add(play); menu.Items.Add(reveal); menu.Items.Add(new MenuFlyoutSeparator()); menu.Items.Add(delete);
        return menu;
    }

    private static string DescribeDate(DateTime when)
    {
        var today = DateTime.Today;
        if (when.Date == today) return "Today " + when.ToString("h:mm tt");
        if (when.Date == today.AddDays(-1)) return "Yesterday";
        return when.Year == today.Year ? when.ToString("MMM d") : when.ToString("MMM d, yyyy");
    }

    // ---------- delete ----------

    /// <summary>Moves a video to the Recycle Bin, with Undo. If it is the open video, playback stops first so the file is free.</summary>
    private async Task DeleteVideoAsync(string path)
    {
        if (_saving || !File.Exists(path)) return;
        // Ask before anything closes if the Recycle Bin cannot take it
        var bin = await Task.Run(() => FileSwap.CheckRecycleBin(path));
        bool permanent = bin != BinCheck.Ok;
        if (permanent && !await ConfirmPermanentDeleteAsync(path, bin)) return;
        bool isOpen = string.Equals(path, _path, StringComparison.OrdinalIgnoreCase);
        if (isOpen)
        {
            if (_editing && _plan != null && !_plan.IsUnchanged)
            {
                await ExitEditAsync();
                if (_editing) return;
            }
            // The next video in the folder, to keep watching after the delete, in the same view
            string next = NeighbourPath(1) ?? NeighbourPath(-1);
            bool wasFull = !_mini;
            await CloseVideoAsync();
            if (_path != null) return;
            if (!await RecycleAsync(path, permanent)) return;
            if (next != null && File.Exists(next)) OpenFile(next, showPlayer: wasFull);
        }
        else if (!await RecycleAsync(path, permanent)) return;
        if (_path == null) LoadRecent();
    }

    /// <summary>Recycles a file with Undo. <paramref name="permanent"/> deletes it outright; the caller must have asked first.</summary>
    private async Task<bool> RecycleAsync(string path, bool permanent = false, string what = null)
    {
        string name = Path.GetFileName(path);
        // "what" names the file in the notices ("Original"), instead of a long file name that fills the notice
        string recycled = what == null ? $"Moved {name} to the Recycle Bin." : $"{what} moved to the Recycle Bin.";
        string deleted = what == null ? $"Deleted {name}." : $"{what} deleted.";
        string restored = what == null ? $"Restored {name}." : $"{what} restored.";
        try
        {
            App.Event("delete.start", $"{path}; permanent={permanent}");
            if (permanent) await Task.Run(() => File.Delete(path));
            else await Task.Run(() => FileSwap.MoveToRecycleBin(path));
            _settings.RememberPosition(path, 0);
            _settings.RecentlyPlayed?.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            SaveSettingsSoon();
            if (permanent) { ShowToast(deleted, seconds: 6); return true; }
            ShowToast(recycled, "Undo", async () =>
            {
                try
                {
                    await Task.Run(() => FileSwap.RestoreFromRecycleBin(path));
                    ShowToast(restored, glyph: "");
                    if (_path == null) LoadRecent();
                }
                catch (Exception ex) { App.Log("undo delete", ex); ShowToast("Could not restore it. It is still in the Recycle Bin.", seconds: 8); }
            }, seconds: 10, glyph: "");
            return true;
        }
        catch (Exception ex)
        {
            App.Log("delete", ex);
            ShowToast("Could not delete " + name + ". " + ex.Message, seconds: 8);
            return false;
        }
    }
}

/// <summary>Creates only the cards requested by the native virtualizing layout.</summary>
internal sealed class VideoCardFactory(Func<RecentVideo, Button> create) : IElementFactory
{
    public UIElement GetElement(ElementFactoryGetArgs args) => create((RecentVideo)args.Data);
    public void RecycleElement(ElementFactoryRecycleArgs args) { }
}
