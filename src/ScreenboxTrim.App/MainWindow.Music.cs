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
        string folder = _settings.MusicFolderOrDefault;
        List<string> files;
        try
        {
            files = await Task.Run(() =>
            {
                if (!Directory.Exists(folder)) return new List<string>();
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true,
                    AttributesToSkip = System.IO.FileAttributes.Hidden | System.IO.FileAttributes.System,
                };
                return Directory.EnumerateFiles(folder, "*", options).Where(MediaFolder.IsAudio).Take(MaxSongs)
                    .OrderBy(f => System.IO.Path.GetFileNameWithoutExtension(f), StringComparer.CurrentCultureIgnoreCase).ToList();
            });
        }
        catch (Exception ex) { App.Log("music", ex); files = new(); }
        if (generation != _musicGeneration || _closing) return;
        App.Event("music.load", "songs=" + files.Count);
        SongList.ItemsSource = files.Select(f => new Song { Path = f }).ToList();
        MusicCount.Text = files.Count == 0 ? "" : (files.Count >= MaxSongs ? "First " + files.Count : files.Count.ToString()) + (files.Count == 1 ? " song in " : " songs in ") + folder;
        MusicEmpty.Visibility = files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        MusicScroll.Visibility = files.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        MusicEmptyText.Text = Directory.Exists(folder)
            ? "Your music library doesn't contain any music content. Add the folder your songs are in."
            : "The music folder is not there. Add the folder your songs are in.";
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

        void Show()
        {
            title.Text = song.Title;
            artist.Text = song.Artist;
            album.Text = song.Album;
            length.Text = song.DurationSeconds > 0 ? MediaFolder.FormatTime(song.DurationSeconds) : "";
            image.Source = song.Cover;
        }
        Show();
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
            if (!song.DetailsRequested) { song.DetailsRequested = true; _ = LoadSongDetailsAsync(song); }
        };
        button.Unloaded += (_, _) => song.PropertyChanged -= changed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, song.Title);
        ToolTipService.SetToolTip(button, song.Path);
        button.Click += (_, _) => OpenFile(song.Path, poster: song.Cover);
        var menu = new MenuFlyout();
        var play = new MenuFlyoutItem { Text = "Play", Icon = new FontIcon { Glyph = "" } };
        play.Click += (_, _) => OpenFile(song.Path, poster: song.Cover);
        var reveal = new MenuFlyoutItem { Text = "Show in File Explorer", Icon = new FontIcon { Glyph = "" } };
        reveal.Click += (_, _) => System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + song.Path + "\"");
        menu.Items.Add(play); menu.Items.Add(reveal);
        button.ContextFlyout = menu;
        return button;
    }

    // ---------- songs in the player ----------

    /// <summary>A song shows its cover art where the picture would be; editing and compressing are for videos only.</summary>
    private void SetAudioMode(string path, ImageSource cover, int generation)
    {
        _isAudio = MediaFolder.IsAudio(path);
        AudioArt.Visibility = _isAudio ? Visibility.Visible : Visibility.Collapsed;
        AudioArtImage.Source = _isAudio ? cover : null;
        var video = _isAudio ? Visibility.Collapsed : Visibility.Visible;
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
