using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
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
    private bool _isAudio;
    /// <summary>Sound only: its card shows a music mark. Known from the extension at once; a sound-only video file a moment later.</summary>
    public bool IsAudio { get => _isAudio; set { if (_isAudio == value) return; _isAudio = value; Changed(nameof(IsAudio)); } }
    public double DurationSeconds { get => _duration; set { _duration = value; Changed(nameof(DurationSeconds)); } }
    /// <summary>The saved position changed (Settings.Positions), so its card redraws its progress line.</summary>
    public void PositionChanged() => Changed("Position");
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

    private void WireLibrary()
    {
        // Screenbox's tab bar: picking a tab swaps the content at once (no slide); the bar slides its own underline
        VideosNav.SelectedItem = VideoFoldersItem;
        VideosNav.SelectionChanged += (_, args) =>
        {
            if (_selectingVideoTab || args.SelectedItem is not NavigationViewItem { Tag: string tag }) return;
            ShowVideoFolders(allVideos: tag == "all");
            EnterVideosContent();
        };
        VideoFoldersBack.Click += (_, _) => { ShowVideoFolders(); EnterVideosContent(); };
    }

    /// <summary>True while code sets the tab, so the selection handler does not run a second time.</summary>
    private bool _selectingVideoTab;

    // ---------- loading ----------

    private async void LoadRecent()
    {
        int generation = ++_recentGeneration;
        var played = (_settings.RecentlyPlayed ?? new()).ToList();
        var watch = Stopwatch.StartNew();
        var videos = new Dictionary<string, RecentVideo>(StringComparer.OrdinalIgnoreCase);
        // Cards reuse the same item (and its loaded thumbnail and length) across refreshes, so a refresh never
        // shows blank pictures that then pop back in. A changed file (new size or date) gets a fresh item.
        if (_videoCache.Count > 1500) _videoCache.Clear();
        RecentVideo Get(FileInfo f)
        {
            if (videos.TryGetValue(f.FullName, out var v)) return v;
            if (!_videoCache.TryGetValue(f.FullName, out v) || v.Size != f.Length || v.Modified != f.LastWriteTime)
                _videoCache[f.FullName] = v = new RecentVideo { Path = f.FullName, Modified = f.LastWriteTime, Size = f.Length, IsAudio = MediaFolder.IsAudio(f.FullName) };
            return videos[f.FullName] = v;
        }

        // First load: Home's Recent row needs only the videos played here, so it shows before the (possibly long)
        // scan of the video folders finishes (2026-12-09). The full pass below keeps these cards when nothing changed.
        if (_homeRecentKey == null && played.Count > 0)
        {
            List<FileInfo> quick;
            try { quick = await Task.Run(() => PlayedFiles(played)); }
            catch (Exception ex) { App.Log("recent quick", ex); quick = new(); }
            if (generation != _recentGeneration || _closing) return;
            if (_homeRecentKey == null && quick.Count > 0)
            {
                ShowHomeRecent(RecentOrder(quick).Select(Get).ToList(), folderFound: true);
                App.Event("home.recent_quick", $"elapsedMs={watch.ElapsedMilliseconds}; played={quick.Count}");
            }
        }

        string folder = null;
        bool folderFound = false;
        List<FileInfo> files;
        List<FileInfo> playedFiles;
        var directories = new List<string>();
        try
        {
            // Every folder check runs here, off the window's thread: an offline network folder can take seconds to answer
            (folder, folderFound, files, playedFiles, directories) = await Task.Run(() =>
            {
                string main = _settings.RecommendedFolderOrDefault;
                var roots = _settings.VideoLibraryRoots();
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true,
                    AttributesToSkip = System.IO.FileAttributes.Hidden | System.IO.FileAttributes.System,
                };
                var existing = roots.Where(Directory.Exists).ToList();
                var rootFolders = existing.SelectMany(root => string.Equals(root, main, StringComparison.OrdinalIgnoreCase)
                    ? Directory.EnumerateDirectories(root, "*", new EnumerationOptions { IgnoreInaccessible = true })
                    : new[] { root }).Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(path => Path.GetFileName(path), StringComparer.CurrentCultureIgnoreCase).ToList();
                // Names starting with a dot are Trimbox's own unfinished save files (".clip.screenbox-trim.mp4"), never videos to show
                var found = existing.SelectMany(root => Directory.EnumerateFiles(root, "*", options))
                    .Where(p => MediaFolder.IsVideo(p) && !Path.GetFileName(p).StartsWith('.'))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Select(p => new FileInfo(p))
                    .OrderByDescending(f => f.LastWriteTimeUtc).Take(MaxLibraryVideos).ToList();
                return (main, Directory.Exists(main), found, PlayedFiles(played), rootFolders);
            });
        }
        catch (Exception ex) { App.Log("recent", ex); files = new(); playedFiles = new(); }
        if (generation != _recentGeneration || _closing) return;
        App.Event("home.recent", $"elapsedMs={watch.ElapsedMilliseconds}; videos={files.Count}; played={playedFiles.Count}");
        folder ??= Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);

        var playedAll = RecentOrder(playedFiles);
        var cont = !_settings.ResumePlayback ? null : playedAll.FirstOrDefault(f => _settings.Positions.TryGetValue(f.FullName, out var ms) && ms > 0
            && !string.Equals(f.FullName, _path, StringComparison.OrdinalIgnoreCase));
        var recent = playedAll.Select(Get).ToList();
        // Search looks through every video the pages know about (MainWindow.Search.cs)
        _searchVideos = files.Concat(playedFiles).Select(Get).Distinct().ToList();

        // Same files and order as last time (going back from the player, mostly): keep the cards and only redraw
        // their progress lines, so nothing is torn down and built again
        string signature = LibrarySignature(folder, folderFound, files, playedAll, cont) + string.Join("|", directories);
        if (signature == _librarySignature)
        {
            App.Event("home.recent_kept", "Nothing changed; progress lines redrawn");
            foreach (var f in files.Concat(playedFiles)) Get(f).PositionChanged();
        }
        else
        {
            _librarySignature = signature;
            RebuildLibrary(folder, folderFound, files, directories, recent, Get);
        }

        // Thumbnails: the Recent cards first, four at a time (ThumbnailGate; awaiting each one in turn loaded them
        // one by one). Other cards load theirs when they scroll into view.
        foreach (var item in recent)
        {
            if (item.ThumbnailRequested) continue;
            item.ThumbnailRequested = true;
            _ = LoadThumbnailAsync(item);
        }
    }

    private string _librarySignature;
    /// <summary>The videos Home's Recent row was built from, so a later pass with the same list keeps the cards.</summary>
    private string _homeRecentKey;

    /// <summary>The played videos that still exist. Any thread.</summary>
    private static List<FileInfo> PlayedFiles(List<string> played) =>
        played.Where(File.Exists).Select(p => new FileInfo(p)).ToList();

    /// <summary>
    /// Home is Screenbox's: one Recent grid. The video you stopped part way through (the old Continue card) is
    /// simply its first card, with its progress line, so it is put first.
    /// </summary>
    private List<FileInfo> RecentOrder(List<FileInfo> playedFiles)
    {
        var cont = !_settings.ResumePlayback ? null : playedFiles.FirstOrDefault(f => !string.Equals(f.FullName, _path, StringComparison.OrdinalIgnoreCase) && _settings.Positions.TryGetValue(f.FullName, out var ms) && ms > 0);
        var ordered = playedFiles.Where(f => cont == null || !string.Equals(f.FullName, cont.FullName, StringComparison.OrdinalIgnoreCase)).ToList();
        if (cont != null) ordered.Insert(0, cont);
        return ordered;
    }

    /// <summary>Home's Recent row and its welcome text. Rebuilds the row only when its videos changed.</summary>
    private void ShowHomeRecent(List<RecentVideo> recent, bool folderFound)
    {
        string key = string.Join("|", recent.Select(v => v.Path + "," + v.Size + "," + v.Modified.Ticks));
        if (key != _homeRecentKey)
        {
            _homeRecentKey = key;
            HomeRows.Children.Clear();
            if (recent.Count > 0) HomeRows.Children.Add(BuildRow("Recent", null, recent));
        }
        HomeWelcome.Visibility = HomeRows.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HomeWelcomeText.Text = folderFound
            ? "Open a video or song, or drop one anywhere in this window. Videos and songs you play show up here."
            : "Open a video or song, or drop one anywhere in this window. Your videos folder was not found, so pick one on the Videos page.";
    }

    /// <summary>Every file on the pages with its size and date, in order, plus the Continue card's video.</summary>
    private static string LibrarySignature(string folder, bool folderFound, List<FileInfo> files, List<FileInfo> played, FileInfo cont)
    {
        var text = new System.Text.StringBuilder(folder).Append('|').Append(folderFound).Append('|').Append(cont?.FullName).Append('|');
        foreach (var f in played) text.Append(f.FullName).Append(',').Append(f.Length).Append(',').Append(f.LastWriteTimeUtc.Ticks).Append(';');
        text.Append('|');
        foreach (var f in files) text.Append(f.FullName).Append(',').Append(f.Length).Append(',').Append(f.LastWriteTimeUtc.Ticks).Append(';');
        return text.ToString();
    }

    private void RebuildLibrary(string folder, bool folderFound, List<FileInfo> files, List<string> directories, List<RecentVideo> recent, Func<FileInfo, RecentVideo> Get)
    {
        // Home: Recent (what you played here), like Screenbox's Recent: every one in a wrapping grid, no "See all"
        string folderName = Path.GetFileName(folder.TrimEnd('\\'));
        ShowHomeRecent(recent, folderFound);

        // Videos: every video, one group per folder, the most recently active folder first
        VideoGroups.Children.Clear();
        _folderRows.Clear();
        string root = Path.GetFullPath(folder).TrimEnd('\\');
        foreach (var group in files.GroupBy(f => f.DirectoryName ?? "", StringComparer.OrdinalIgnoreCase))
        {
            string dir = group.Key.TrimEnd('\\');
            string title = string.Equals(dir, root, StringComparison.OrdinalIgnoreCase) ? folderName : Path.GetFileName(dir);
            string parent = Path.GetDirectoryName(dir) ?? "";
            string where = string.Equals(dir, root, StringComparison.OrdinalIgnoreCase) || string.Equals(parent.TrimEnd('\\'), root, StringComparison.OrdinalIgnoreCase)
                ? "" : Path.GetFileName(parent) + "   ·   ";
            int n = group.Count();
            var groupRow = BuildRow(title, where + (n == 1 ? "1 video" : n + " videos"), group.Select(Get).ToList(), foldKey: dir);
            VideoGroups.Children.Add(groupRow);
            _folderRows.Add((dir, title, n, groupRow));
        }
        _videoDirectories = directories;
        BuildFolderChips();
    }

    private const int MaxLibraryVideos = 1000;
    private readonly Dictionary<string, RecentVideo> _videoCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim ThumbnailGate = new(4, 4);

    private static async Task LoadThumbnailAsync(RecentVideo item)
    {
        await ThumbnailGate.WaitAsync();
        try
        {
            if (!item.IsAudio) item.IsAudio = await Task.Run(() => MediaFolder.IsAudioContent(item.Path));
            var file = await StorageFile.GetFileFromPathAsync(item.Path);
            // SingleItem keeps the video's own shape (VideosView crops it to about 1.46:1). The same picture covers the player
            // while a clip opens, so a cropped one made the picture jump wider when the video started (2026-12-09).
            // A song's picture is its cover art, if it has one
            using (var thumb = await file.GetThumbnailAsync(item.IsAudio ? ThumbnailMode.MusicView : ThumbnailMode.SingleItem, 320, ThumbnailOptions.ResizeThumbnail))
            {
                if (thumb != null && thumb.Type == ThumbnailType.Image && item.Thumbnail == null)
                {
                    var bmp = new BitmapImage();
                    await bmp.SetSourceAsync(thumb);
                    item.Thumbnail ??= bmp;
                }
            }
            var length = item.IsAudio
                ? (await file.Properties.GetMusicPropertiesAsync()).Duration
                : (await file.Properties.GetVideoPropertiesAsync()).Duration;
            if (length > TimeSpan.Zero) item.DurationSeconds = length.TotalSeconds;
        }
        catch (Exception ex) { App.Event("home.thumbnail_failed", ex.GetType().Name + ": " + ex.Message); }
        finally { ThumbnailGate.Release(); }
    }

    // ---------- folder chips (Videos page) ----------

    private readonly List<(string Dir, string Title, int Count, FrameworkElement Row)> _folderRows = new();
    private string _folderFilter;
    private bool _allVideos;
    private List<string> _videoDirectories = new();

    private void BuildFolderChips()
    {
        FolderChips.Children.Clear();
        foreach (string directory in _videoDirectories)
        {
            int count = _folderRows.Where(row => IsWithinFolder(row.Dir, directory)).Sum(row => row.Count);
            var icon = new FontIcon { Glyph = "\uE8B7", FontSize = 42 };
            var picture = new Border
            {
                Width = 212, Height = 120, CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                Child = icon,
            };
            string title = Path.GetFileName(directory);
            if (string.IsNullOrEmpty(title)) title = directory;
            string countText = count == 0 ? "Empty" : count == 1 ? "1 item" : $"{count:N0} items";
            var name = new TextBlock { Text = title, MaxWidth = 212, TextTrimming = TextTrimming.CharacterEllipsis,
                Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] };
            var detail = new TextBlock { Text = countText, Opacity = 0.72 };
            var chipContent = new StackPanel { Spacing = 4, Children = { picture, name, detail } };
            var card = new Button
            {
                Tag = directory, Margin = new Thickness(0, 0, 12, 12), Padding = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = chipContent
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, $"{title}, {countText}");
            ToolTipService.SetToolTip(card, directory);
            WireContentHover(card);
            NoHoverFill(card);
            // Folder cards get the same edge light and rise as video cards (Thomas, 2026-11-27)
            AddCardEdge(picture, 4f);
            WireLift(card, chipContent);
            card.Click += (_, _) => { _folderFilter = directory; _allVideos = false; UpdateVideoFolderView(); EnterVideosContent(); };
            FolderChips.Children.Add(card);
        }
        if (_folderFilter != null && !_videoDirectories.Contains(_folderFilter, StringComparer.OrdinalIgnoreCase))
            _folderFilter = null;
        UpdateVideoFolderView();
    }

    private static bool IsWithinFolder(string path, string root)
    {
        string relative = Path.GetRelativePath(root, path);
        return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }

    private void ShowVideoFolders(bool allVideos = false)
    {
        _allVideos = allVideos;
        _folderFilter = null;
        UpdateVideoFolderView();
    }

    private void UpdateVideoFolderView()
    {
        bool folders = !_allVideos && _folderFilter == null;
        // The tab bar follows (only changes when something else, like "See all", chose the view)
        var tab = _allVideos ? AllVideosItem : VideoFoldersItem;
        if (!ReferenceEquals(VideosNav.SelectedItem, tab))
        {
            _selectingVideoTab = true;
            try { VideosNav.SelectedItem = tab; } finally { _selectingVideoTab = false; }
        }
        VideoFoldersBack.Visibility = _folderFilter == null ? Visibility.Collapsed : Visibility.Visible;
        FolderChips.Visibility = folders ? Visibility.Visible : Visibility.Collapsed;
        VideoGroups.Visibility = folders ? Visibility.Collapsed : Visibility.Visible;
        int count = 0;
        foreach (var row in _folderRows)
        {
            bool visible = !folders && (_folderFilter == null || IsWithinFolder(row.Dir, _folderFilter));
            row.Row.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (visible) count += row.Count;
        }
        VideosCount.Text = folders ? "Videos" : _folderFilter != null
            ? Path.GetFileName(_folderFilter) : count == 1 ? "1 video" : $"{count:N0} videos";
        bool empty = folders ? _videoDirectories.Count == 0 : count == 0;
        ShowEmpty(VideosEmpty, empty);
        VideosScroll.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (empty && folders) VideosEmptyText.Text = "Add a folder, or choose All videos to see clips in the Videos folder itself.";
        else if (empty && _folderFilter != null) VideosEmptyText.Text = "This folder doesn't contain any videos.";
        else VideosEmptyText.Text = "Add a folder that contains videos.";
        VideosScroll.ChangeView(null, 0, null, true);
    }

    private Button BuildFolderCard(string title, int count, string dir, string singular, string plural)
    {
        var icon = new FontIcon { Glyph = dir == null ? "" : "", FontSize = 19, HorizontalAlignment = HorizontalAlignment.Left };
        var name = new TextBlock
        {
            Text = title, MaxWidth = 176, TextTrimming = TextTrimming.CharacterEllipsis,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        };
        var countText = new TextBlock
        {
            Text = count.ToString("N0", CultureInfo.CurrentCulture) + " " + (count == 1 ? singular : plural),
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Opacity = 0.8,
        };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(countText, Microsoft.UI.Xaml.FontNumeralAlignment.Tabular);
        var content = new StackPanel { Spacing = 4, Children = { icon, name, countText } };
        var card = new Button
        {
            Content = content, Tag = dir, MinWidth = 136, MinHeight = 84, Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(6), HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, title + ", " + countText.Text);
        ToolTipService.SetToolTip(card, dir ?? title);
        WireContentHover(card);
        AddCardEdge(card);
        return card;
    }

    private static void SetFolderCardSelection(Button card, bool selected)
    {
        if (selected) card.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        else card.ClearValue(FrameworkElement.StyleProperty);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(card, selected ? "Selected" : "");
    }

    // ---------- rows and cards ----------

    /// <param name="foldKey">Videos page: the heading folds its group open and closed; the key remembers it for this run.</param>
    /// <param name="linkText">Home: "See all" on the right of the heading; <paramref name="linkClick"/> gets the row's grid and the link.</param>
    private FrameworkElement BuildRow(string title, string caption, List<RecentVideo> items, string foldKey = null,
        string linkText = null, Action<ItemsRepeater, HyperlinkButton> linkClick = null)
    {
        var row = new StackPanel { Spacing = 8 };
        var header = new Grid { ColumnSpacing = 10, MinHeight = 32 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleText = new TextBlock { Text = title, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        // The cards sit in a host whose height can be animated, so folding clips them instead of laying them out again
        var gridHost = new Grid();
        FrameworkElement titlePart = titleText;
        RotateTransform turn = null;
        if (foldKey != null)
        {
            var chevron = new FontIcon { Glyph = "", FontSize = 12, Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"], RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5) };
            turn = new RotateTransform();
            chevron.RenderTransform = turn;
            var inner = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            inner.Children.Add(chevron); inner.Children.Add(titleText);
            var toggle = new Button
            {
                Content = inner, Padding = new Thickness(8, 2, 10, 4), Margin = new Thickness(-8, 0, 0, 0), BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), HorizontalAlignment = HorizontalAlignment.Left,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, "Show or hide " + title);
            if (_foldedFolders.Contains(foldKey)) { gridHost.Visibility = Visibility.Collapsed; turn.Angle = -90; }
            WireContentHover(toggle);
            titlePart = toggle;
        }
        header.Children.Add(titlePart);
        if (linkText != null)
        {
            var link = new HyperlinkButton { Content = linkText, Padding = new Thickness(8, 4, 8, 4), VerticalAlignment = VerticalAlignment.Center };
            WireContentHover(link);
            Grid.SetColumn(link, 1); header.Children.Add(link);
            row.Tag = link;
        }
        else if (caption != null)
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
        gridHost.Children.Add(grid);
        if (foldKey != null && titlePart is Button foldButton)
            foldButton.Click += (_, _) => ToggleFold(foldKey, gridHost, grid, turn);
        if (linkText != null && row.Tag is HyperlinkButton seeAll && linkClick != null)
            seeAll.Click += (_, _) => linkClick(grid, seeAll);
        row.Children.Add(header);
        row.Children.Add(gridHost);
        return row;
    }

    private Button BuildCard(RecentVideo item)
    {
        var thumbHost = new Grid { Width = CardThumbWidth, Height = CardThumbHeight, CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x23, 0x23, 0x23)) };
        thumbHost.Children.Add(new FontIcon { Glyph = "", FontSize = 24, Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"] });
        var placeholder = (FontIcon)thumbHost.Children[0];
        var image = new Image { Stretch = Stretch.UniformToFill, Source = item.Thumbnail };
        thumbHost.Children.Add(image);
        // A sound file: a music note where a video has its camera. Cover art fills the picture, so then the note
        // sits in a small tag in the top left corner instead.
        var soundTag = new Border
        {
            Child = new FontIcon { Glyph = "\uE8D6", FontSize = 12, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xF2, 0xF2, 0xF2)) },
            Padding = new Thickness(6, 4, 6, 4), CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xB8, 0, 0, 0)),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(6, 6, 0, 0), IsHitTestVisible = false, Visibility = Visibility.Collapsed,
        };
        void ShowKind()
        {
            if (item.IsAudio)
            {
                placeholder.Glyph = "\uE8D6";
                placeholder.FontSize = 36;
            }
            soundTag.Visibility = item.IsAudio && image.Source != null ? Visibility.Visible : Visibility.Collapsed;
        }
        // Hover preview: frames from across the video over the thumbnail, picked by where the mouse is, with a thin
        // line along the bottom showing that spot. Fades in and out over 120 ms.
        var preview = new Image { Stretch = Stretch.UniformToFill, Opacity = 0, IsHitTestVisible = false };
        var spot = new Rectangle
        {
            Height = 3, Width = CardThumbWidth, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            Scale = new System.Numerics.Vector3(0, 1, 1),
            Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)), Opacity = 0, IsHitTestVisible = false,
        };
        if (_uiSettings.AnimationsEnabled)
        {
            preview.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) };
            spot.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) };
        }
        thumbHost.Children.Add(preview);
        thumbHost.Children.Add(spot);
        thumbHost.Children.Add(soundTag);
        ShowKind();
        var track = new Grid { VerticalAlignment = VerticalAlignment.Bottom, Height = 4, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x80, 0, 0, 0)), Visibility = Visibility.Collapsed };
        var progress = new Rectangle { HorizontalAlignment = HorizontalAlignment.Left, Fill = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] };
        track.Children.Add(progress);
        thumbHost.Children.Add(track);
        // Card design A "Tidy" (Thomas, 2026-12-05): the length sits on the picture, bottom right, on a dark tag, so the
        // line under the title is only size and date. It sits above the resume bar when that shows.
        var lengthText = new TextBlock
        {
            FontSize = 12, LineHeight = 16, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xF2, 0xF2, 0xF2)),
        };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(lengthText, Microsoft.UI.Xaml.FontNumeralAlignment.Tabular);
        var lengthTag = new Border
        {
            Child = lengthText, Padding = new Thickness(6, 1, 6, 1), CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xB8, 0, 0, 0)),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 6, 6), IsHitTestVisible = false, Visibility = Visibility.Collapsed,
        };
        thumbHost.Children.Add(lengthTag);
        // Screenbox's round accent play button, shown while the pointer is over the card. Design A puts it in the
        // middle of the picture, clear of the length tag.
        var playCircle = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(20),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Background = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"], Opacity = 0, IsHitTestVisible = false,
            Child = new FontIcon { Glyph = "\uE768", FontSize = 16, Foreground = (Brush)Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"] },
        };
        // The play circle fades in and grows from 80% when the card is hovered, grows a little more with the mouse on
        // it, and dips while pressed (about 120 ms, ease-out, no bounce). Its size is set in ShowCircle below.
        playCircle.CenterPoint = new System.Numerics.Vector3(20, 20, 0);
        playCircle.Scale = new System.Numerics.Vector3(0.8f, 0.8f, 1);
        if (_uiSettings.AnimationsEnabled)
        {
            playCircle.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) };
            playCircle.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(120) };
        }
        thumbHost.Children.Add(playCircle);

        var detail = new TextBlock
        {
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"],
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
        };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(detail, Microsoft.UI.Xaml.FontNumeralAlignment.Tabular);

        Button cardButton = null;
        string CardName() => item.IsAudio ? item.Title + ", audio" : item.Title;
        void ShowDuration()
        {
            // Size and date under the title, so you can tell what is worth compressing or deleting; the length is on the picture
            string date = DescribeDate(item.Modified);
            detail.Text = item.Size > 0 ? MediaFolder.FormatSize(item.Size) + "  ·  " + date : date;
            lengthText.Text = item.DurationSeconds > 0 ? MediaFolder.FormatTime(item.DurationSeconds) : "";
            lengthTag.Visibility = item.DurationSeconds > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (item.DurationSeconds > 0 && _settings.ResumePlayback && _settings.Positions.TryGetValue(item.Path, out var ms) && ms > 0)
            {
                progress.Width = CardThumbWidth * Math.Clamp(ms / 1000.0 / item.DurationSeconds, 0, 1);
                track.Visibility = Visibility.Visible;
            }
            else track.Visibility = Visibility.Collapsed;
            lengthTag.Margin = new Thickness(0, 0, 6, track.Visibility == Visibility.Visible ? 10 : 6);
        }
        ShowDuration();
        PropertyChangedEventHandler changed = (_, e) =>
        {
            if (e.PropertyName == nameof(RecentVideo.Thumbnail))
            {
                // A picture that arrives while the card is showing fades in (150 ms) instead of popping in
                bool arriving = image.Source == null && item.Thumbnail != null;
                image.Source = item.Thumbnail;
                if (arriving && _uiSettings.AnimationsEnabled) _ = Motion.Run(null, new Motion.Tween(image, "Opacity", 0, 1, 150, Motion.Curve.Linear));
                ShowKind();
            }
            else if (e.PropertyName == nameof(RecentVideo.IsAudio))
            {
                ShowKind();
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cardButton, CardName());
            }
            else if (e.PropertyName == nameof(RecentVideo.DurationSeconds) || e.PropertyName == "Position") ShowDuration();
        };

        var title = new TextBlock
        {
            Text = item.Title, MaxLines = 2, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, LineHeight = 20,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Top,
        };
        // Always two lines of space (Thomas, 2026-11-27, Spec v10 design 1), so every card's info line sits at the same
        // height. The box holds the space: a TextBlock given Height 40 still draws one line only 20 px tall.
        var titleBox = new Grid { Height = 40, Children = { title } };
        var text = new StackPanel { Padding = new Thickness(4, 0, 4, 0) };
        text.Children.Add(titleBox); text.Children.Add(detail);
        var content = new StackPanel { Width = CardWidth - 8, Spacing = 6 };
        // The picture sits over a layer that holds its rise shadow (see MainWindow.Lift.cs)
        var shadowLayer = new Border { Width = CardThumbWidth, Height = CardThumbHeight, IsHitTestVisible = false };
        var thumbWrap = new Grid { Width = CardThumbWidth, Height = CardThumbHeight };
        thumbWrap.Children.Add(shadowLayer); thumbWrap.Children.Add(thumbHost);
        content.Children.Add(thumbWrap); content.Children.Add(text);

        var card = new Button
        {
            Content = content, Width = CardWidth, Height = CardHeight, Padding = new Thickness(4), CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Top,
        };
        // Screenbox's card press: the whole card shrinks to 95% while held (ItemContainer.xaml, 0.95), and springs back
        card.Loaded += (_, _) => card.CenterPoint = new System.Numerics.Vector3((float)(CardWidth / 2), (float)(CardHeight / 2), 0);
        if (_uiSettings.AnimationsEnabled) card.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(100) };
        // Hover preview state: frames load after the mouse rests on the card for 350 ms, so passing over cards costs nothing
        BitmapImage[] frames = null;
        bool over = false;
        int hoverId = 0;
        Windows.Foundation.Point? last = null;
        Microsoft.UI.Dispatching.DispatcherQueueTimer wait = null;
        void ShowFrameAt(Windows.Foundation.Point p)
        {
            if (frames == null) return;
            bool inside = p.X >= 0 && p.Y >= 0 && p.X < CardThumbWidth && p.Y < CardThumbHeight;
            if (!inside) { preview.Opacity = 0; spot.Opacity = 0; return; }
            double at = Math.Clamp(p.X / CardThumbWidth, 0, 0.9999);
            var frame = frames[(int)(at * frames.Length)];
            if (preview.Source != frame) preview.Source = frame;
            spot.Scale = new System.Numerics.Vector3((float)at, 1, 1);
            preview.Opacity = 1;
            spot.Opacity = 1;
        }
        async void LoadFrames(int id)
        {
            // A song has no frames to flip through
            if (_tools == null || item.IsAudio || item.DurationSeconds <= 0) return;
            var files = await CardPreview.GetAsync(_tools.Ffmpeg, item.Path, item.DurationSeconds);
            if (files == null || id != hoverId || !over) return;
            frames = files.Select(f => new BitmapImage { DecodePixelWidth = CardPreview.FrameWidth, UriSource = new Uri(f) }).ToArray();
            if (last.HasValue) ShowFrameAt(last.Value);
        }
        bool onCircle = false, pressedDown = false;
        void ShowCircle()
        {
            playCircle.Opacity = over ? 1 : 0;
            float s = !over ? 0.8f : pressedDown && onCircle ? 0.92f : onCircle ? 1.12f : 1f;
            playCircle.Scale = new System.Numerics.Vector3(s, s, 1);
        }
        void Hover(bool isOver)
        {
            over = isOver;
            if (!isOver) { onCircle = false; pressedDown = false; }
            ShowCircle();
            ++hoverId;
            wait?.Stop();
            if (!isOver)
            {
                card.Scale = System.Numerics.Vector3.One;
                preview.Opacity = 0;
                spot.Opacity = 0;
                last = null;
                return;
            }
            if (!_settings.HoverPreview) return;
            if (frames != null) return;
            if (wait == null)
            {
                wait = DispatcherQueue.CreateTimer();
                wait.Interval = TimeSpan.FromMilliseconds(350);
                wait.IsRepeating = false;
                wait.Tick += (_, _) => { if (over) LoadFrames(hoverId); };
            }
            wait.Start();
        }
        card.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            if (over)
            {
                var c = e.GetCurrentPoint(playCircle).Position;
                bool on = c.X >= 0 && c.Y >= 0 && c.X < 40 && c.Y < 40;
                if (on != onCircle) { onCircle = on; ShowCircle(); }
            }
            if (!over || !_settings.HoverPreview) return;
            var p = e.GetCurrentPoint(thumbHost).Position;
            last = p;
            ShowFrameAt(p);
        }), true);
        void Press(bool down)
        {
            card.Scale = down ? new System.Numerics.Vector3(0.95f, 0.95f, 1) : System.Numerics.Vector3.One;
            pressedDown = down;
            if (over) ShowCircle();
        }
        card.PointerEntered += (_, e) =>
        {
            if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse) Hover(true);
        };
        card.PointerExited += (_, _) => Hover(false);
        card.PointerCanceled += (_, _) => Hover(false);
        card.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => Press(true)), true);
        card.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => Press(false)), true);
        card.PointerCaptureLost += (_, _) => card.Scale = System.Numerics.Vector3.One;
        cardButton = card;
        card.Loaded += (_, _) =>
        {
            item.PropertyChanged -= changed;
            item.PropertyChanged += changed;
            image.Source = item.Thumbnail;
            ShowKind();
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, CardName());
            ShowDuration();
            if (!item.ThumbnailRequested) { item.ThumbnailRequested = true; _ = LoadThumbnailAsync(item); }
        };
        card.Unloaded += (_, _) => item.PropertyChanged -= changed;
        // No hover text on cards (Thomas, 2026-11-18): the name is already on the card
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, CardName());
        WireContentHover(card);
        NoHoverFill(card);
        // The picture and text rise together with the edge light on them (the card itself stays put under the mouse)
        // The light runs round the picture only (Thomas, 2026-12-05): round the whole card it also framed the text,
        // which has no box of its own, so a lone lit line showed beside the title. It still rises with the card.
        AddCardEdge(thumbWrap, 4f);
        WireLift(card, content, AddRiseShadow(shadowLayer, CardThumbWidth, CardThumbHeight));
        card.Tag = CardMark;
        card.Click += (_, _) => OpenFrom(thumbHost, () => OpenFile(item.Path, poster: item.Thumbnail));
        card.ContextFlyout = CardMenu(() => item);
        return card;
    }

    private MenuFlyout CardMenu(Func<RecentVideo> item)
    {
        var menu = new MenuFlyout();
        LightPopup(menu);
        var play = new MenuFlyoutItem { Text = "Play", Icon = new FontIcon { Glyph = "" } };
        play.Click += (_, _) => { var v = item(); if (v != null) OpenFile(v.Path, poster: v.Thumbnail); };
        var reveal = new MenuFlyoutItem { Text = "Show in File Explorer", Icon = new FontIcon { Glyph = "" } };
        reveal.Click += (_, _) => { var v = item(); if (v != null) Process.Start("explorer.exe", "/select,\"" + v.Path + "\""); };
        var delete = new MenuFlyoutItem { Text = "Move to Recycle Bin", Icon = new FontIcon { Glyph = "" } };
        delete.Click += async (_, _) => { var v = item(); if (v != null) await DeleteVideoAsync(v.Path); };
        menu.Items.Add(play); menu.Items.Add(reveal); menu.Items.Add(PropertiesItem(() => item()?.Path));
        menu.Items.Add(new MenuFlyoutSeparator()); menu.Items.Add(delete);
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
            await CloseVideoAsync(keepWindow: next != null);
            if (_path != null) return;
            if (!await RecycleAsync(path, permanent)) { ShowNormalWindowForPages(); return; }
            if (next != null && File.Exists(next)) OpenFile(next, showPlayer: wasFull);
            else ShowNormalWindowForPages();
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
