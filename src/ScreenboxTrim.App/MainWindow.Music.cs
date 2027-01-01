using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace ScreenboxTrim;

/// <summary>One song on the Music page. Title, artist, album, length and cover load when its row first shows.</summary>
public sealed class Song : INotifyPropertyChanged
{
    public string Path { get; init; }
    private string _title, _artist = "", _album = "";
    private double _duration;
    private ImageSource _cover;
    public string Title { get => _title ?? System.IO.Path.GetFileNameWithoutExtension(Path); set { _title = value; Changed(nameof(Title)); } }
    public string Artist { get => _artist; set { _artist = value; Changed(nameof(Artist)); } }
    public string Album { get => _album; set { _album = value; Changed(nameof(Album)); } }
    public double DurationSeconds { get => _duration; set { _duration = value; Changed(nameof(DurationSeconds)); } }
    public ImageSource Cover { get => _cover; set { _cover = value; Changed(nameof(Cover)); } }
    public bool DetailsRequested { get; set; }
    public event PropertyChangedEventHandler PropertyChanged;
    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

// The Music page, and how songs look in the player (cover art instead of a picture).
public sealed partial class MainWindow
{
    private const int MaxSongs = 5000;
    private int _musicGeneration;
    private bool _isAudio;
    private string _musicFolderFilter;

    private void WireMusic()
    {
        MusicFolderButton.Click += async (_, _) => await PickMusicFolderAsync();
        MusicAddFolderButton.Click += async (_, _) => await PickMusicFolderAsync();
        ChangeMusicFolderButton.Click += async (_, _) => await PickMusicFolderAsync();
        ResetMusicFolderButton.Click += (_, _) => { _settings.MusicFolder = null; SaveSettingsSoon(); ShowSettingsValues(); LoadMusic(); };
        SongList.ItemTemplate = new SongRowFactory(BuildSongRow);
    }

    private async Task PickMusicFolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        if (folder == null) return;
        _settings.MusicFolder = folder.Path;
        SaveSettingsSoon();
        ShowSettingsValues();
        LoadMusic();
    }

    private async void LoadMusic()
    {
        int generation = ++_musicGeneration;
        // Folder checks run off the window's thread: an offline network folder can take seconds to answer (2026-12-09)
        string folder = _settings.MusicFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        bool found = false;
        List<string> files;
        try
        {
            (folder, found, files) = await Task.Run(() =>
            {
                string music = _settings.MusicFolderOrDefault;
                if (!Directory.Exists(music)) return (music, false, new List<string>());
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true,
                    AttributesToSkip = System.IO.FileAttributes.Hidden | System.IO.FileAttributes.System,
                };
                return (music, true, Directory.EnumerateFiles(music, "*", options)
                    .Where(f => MediaFolder.IsAudio(f) && !System.IO.Path.GetFileName(f).StartsWith('.')).Take(MaxSongs)
                    .OrderBy(f => System.IO.Path.GetFileNameWithoutExtension(f), StringComparer.CurrentCultureIgnoreCase).ToList());
            });
        }
        catch (Exception ex) { App.Log("music", ex); files = new(); }
        if (generation != _musicGeneration || _closing) return;
        App.Event("music.load", "songs=" + files.Count);
        _searchSongs = files.Select(f => new Song { Path = f }).ToList();
        BuildMusicFolderCards();
        ApplyMusicFolderFilter();
        MusicCount.Text = files.Count == 0 ? "" : (files.Count >= MaxSongs ? "First " + files.Count : files.Count.ToString()) + (files.Count == 1 ? " song in " : " songs in ") + folder;
        ShowEmpty(MusicEmpty, files.Count == 0);
        MusicScroll.Visibility = files.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        MusicEmptyText.Text = found
            ? "Your music library doesn't contain any music content. Add the folder your songs are in."
            : "The music folder is not there. Add the folder your songs are in.";
    }

    private void BuildMusicFolderCards()
    {
        MusicFolders.Children.Clear();
        var folders = _searchSongs.GroupBy(song => Path.GetDirectoryName(song.Path), StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => Path.GetFileName(group.Key), StringComparer.CurrentCultureIgnoreCase).ToList();
        MusicFoldersScroll.Visibility = folders.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (folders.Count == 1) _musicFolderFilter = folders[0].Key;
        else if (!folders.Any(group => string.Equals(group.Key, _musicFolderFilter, StringComparison.OrdinalIgnoreCase)))
            _musicFolderFilter = null;

        void Add(string title, int count, string path)
        {
            var card = BuildFolderCard(title, count, path, "song", "songs");
            card.Click += (_, _) =>
            {
                if (string.Equals(_musicFolderFilter, path, StringComparison.OrdinalIgnoreCase)) return;
                _musicFolderFilter = path;
                ApplyMusicFolderFilter();
                MusicScroll.ChangeView(null, 0, null, true);
                if (_uiSettings.AnimationsEnabled)
                    _ = Motion.Run(null, new Motion.Tween(MusicContent, "Opacity", 0, 1, 150, Motion.Curve.Linear));
            };
            MusicFolders.Children.Add(card);
        }
        if (folders.Count > 1) Add("All songs", _searchSongs.Count, null);
        foreach (var group in folders)
        {
            string name = Path.GetFileName(group.Key);
            Add(string.IsNullOrEmpty(name) ? group.Key : name, group.Count(), group.Key);
        }
    }

    private void ApplyMusicFolderFilter()
    {
        SongList.ItemsSource = _musicFolderFilter == null ? _searchSongs
            : _searchSongs.Where(song => string.Equals(Path.GetDirectoryName(song.Path), _musicFolderFilter, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var card in MusicFolders.Children.OfType<Button>())
            SetFolderCardSelection(card, string.Equals(card.Tag as string, _musicFolderFilter, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task LoadSongDetailsAsync(Song song)
    {
        await ThumbnailGate.WaitAsync();
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(song.Path);
            var props = await file.Properties.GetMusicPropertiesAsync();
            if (!string.IsNullOrWhiteSpace(props.Title)) song.Title = props.Title;
            song.Artist = !string.IsNullOrWhiteSpace(props.Artist) ? props.Artist : props.AlbumArtist ?? "";
            song.Album = props.Album ?? "";
            if (props.Duration > TimeSpan.Zero) song.DurationSeconds = props.Duration.TotalSeconds;
            using var thumb = await file.GetThumbnailAsync(ThumbnailMode.MusicView, 96, ThumbnailOptions.ResizeThumbnail);
            if (thumb != null && thumb.Type == ThumbnailType.Image)
            {
                var bmp = new BitmapImage();
                await bmp.SetSourceAsync(thumb);
                song.Cover = bmp;
            }
        }
        catch (Exception ex) { App.Event("music.details_failed", ex.GetType().Name + ": " + ex.Message); }
        finally { ThumbnailGate.Release(); }
    }

    /// <summary>A Screenbox-style song row: cover, title, artist, album, length.</summary>
    private Button BuildSongRow(Song song)
    {
        var cover = new Grid { Width = 40, Height = 40, CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x2A, 0x2A, 0x2A)) };
        cover.Children.Add(new FontIcon { Glyph = "", FontSize = 16, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x8A, 0x8A, 0x8A)) });
        var image = new Image { Stretch = Stretch.UniformToFill };
        cover.Children.Add(image);
        // The song that is open now: its cover is dimmed under an accent speaker, and its title is in the accent colour
        var playing = new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xA6, 0, 0, 0)), Visibility = Visibility.Collapsed, IsHitTestVisible = false,
            Child = new FontIcon { Glyph = "", FontSize = 16, Foreground = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"] },
        };
        cover.Children.Add(playing);
        var secondary = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xC5, 0xC5, 0xC5));
        var title = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] };
        var artist = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Foreground = secondary };
        var album = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Foreground = secondary };
        var length = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = secondary, MinWidth = 48, TextAlignment = TextAlignment.Right };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(length, Microsoft.UI.Xaml.FontNumeralAlignment.Tabular);

        var row = new Grid { ColumnSpacing = 16 };
        foreach (var w in new[] { new GridLength(40), new GridLength(2, GridUnitType.Star), new GridLength(1, GridUnitType.Star), new GridLength(1, GridUnitType.Star), GridLength.Auto })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        Grid.SetColumn(title, 1); Grid.SetColumn(artist, 2); Grid.SetColumn(album, 3); Grid.SetColumn(length, 4);
        row.Children.Add(cover); row.Children.Add(title); row.Children.Add(artist); row.Children.Add(album); row.Children.Add(length);
        row.SizeChanged += (_, e) =>
        {
            bool showAlbum = e.NewSize.Width >= 520;
            if ((album.Visibility == Visibility.Visible) == showAlbum) return;
            album.Visibility = showAlbum ? Visibility.Visible : Visibility.Collapsed;
            row.ColumnDefinitions[3].Width = showAlbum ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        };

        void Show()
        {
            title.Text = song.Title;
            artist.Text = song.Artist;
            album.Text = song.Album;
            length.Text = song.DurationSeconds > 0 ? MediaFolder.FormatTime(song.DurationSeconds) : "";
            // A cover that arrives while the row is showing fades in (150 ms), like the video cards' pictures
            bool arriving = image.Source == null && song.Cover != null;
            image.Source = song.Cover;
            if (arriving && _uiSettings.AnimationsEnabled && image.XamlRoot != null) _ = Motion.Run(null, new Motion.Tween(image, "Opacity", 0, 1, 150, Motion.Curve.Linear));
        }
        void ShowPlaying()
        {
            bool now = _path != null && string.Equals(_path, song.Path, StringComparison.OrdinalIgnoreCase);
            playing.Visibility = now ? Visibility.Visible : Visibility.Collapsed;
            if (now) title.Foreground = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"];
            else title.ClearValue(TextBlock.ForegroundProperty);
        }
        Show();
        ShowPlaying();
        PropertyChangedEventHandler changed = (_, _) => Show();

        var button = new Button
        {
            Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 6, 12, 6), MinHeight = 52, CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
        };
        button.Loaded += (_, _) =>
        {
            song.PropertyChanged -= changed;
            song.PropertyChanged += changed;
            Show();
            ShowPlaying();
            _songRows.Add(ShowPlaying);
            if (!song.DetailsRequested) { song.DetailsRequested = true; _ = LoadSongDetailsAsync(song); }
        };
        button.Unloaded += (_, _) => { song.PropertyChanged -= changed; _songRows.Remove(ShowPlaying); };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, song.Title);
        ToolTipService.SetToolTip(button, song.Path);
        // Rows come in one after another with the page (CardsIn) and get the cards' lit edge (Thomas, 2026-11-18)
        button.Tag = CardMark;
        WireContentHover(button);
        AddCardEdge(button, 4f);
        button.Click += (_, _) => OpenFile(song.Path, poster: song.Cover);
        var menu = new MenuFlyout();
        LightPopup(menu);
        var play = new MenuFlyoutItem { Text = "Play", Icon = new FontIcon { Glyph = "" } };
        play.Click += (_, _) => OpenFile(song.Path, poster: song.Cover);
        var reveal = new MenuFlyoutItem { Text = "Show in File Explorer", Icon = new FontIcon { Glyph = "" } };
        reveal.Click += (_, _) => System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + song.Path + "\"");
        menu.Items.Add(play); menu.Items.Add(reveal); menu.Items.Add(PropertiesItem(() => song.Path));
        button.ContextFlyout = menu;
        return button;
    }

    // ---------- songs in the player ----------

    /// <summary>A song shows its cover art where the picture would be; editing and compressing are for videos only.</summary>
    private void SetAudioMode(string path, ImageSource cover, int generation)
    {
        _isAudio = MediaFolder.IsAudioContent(path);
        AudioArt.Visibility = _isAudio ? Visibility.Visible : Visibility.Collapsed;
        AudioArtImage.Source = _isAudio ? cover : null;
        // Trim and Compress work on files on this PC: not for songs, and not for a web address
        var video = _isAudio || IsUrl(path) ? Visibility.Collapsed : Visibility.Visible;
        EditToggle.Visibility = CompressButton.Visibility = video;
        if (_isAudio && cover == null) _ = LoadCoverAsync(path, generation);
    }

    private async Task LoadCoverAsync(string path, int generation)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var thumb = await file.GetThumbnailAsync(ThumbnailMode.MusicView, 640, ThumbnailOptions.ResizeThumbnail);
            if (thumb == null || thumb.Type != ThumbnailType.Image || generation != _openGeneration) return;
            var bmp = new BitmapImage();
            await bmp.SetSourceAsync(thumb);
            if (generation == _openGeneration && _isAudio) AudioArtImage.Source = bmp;
        }
        catch (Exception ex) { App.Event("music.cover_failed", ex.GetType().Name + ": " + ex.Message); }
    }
}

/// <summary>Creates only the song rows the list shows.</summary>
internal sealed class SongRowFactory(Func<Song, Button> create) : IElementFactory
{
    public UIElement GetElement(ElementFactoryGetArgs args) => create((Song)args.Data);
    public void RecycleElement(ElementFactoryRecycleArgs args) { }
}
