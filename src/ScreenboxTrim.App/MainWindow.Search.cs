using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace ScreenboxTrim;

// Search like Screenbox's (Spec v7 C, built 2026-11-18): a box at the top of the left menu, Ctrl+F, a few
// suggestions per type while typing (names that start with the words first), and Enter for a results page grouped
// by type. It looks only through the videos and songs the pages already found; nothing extra is scanned.
public sealed partial class MainWindow
{
    private List<RecentVideo> _searchVideos = new();
    private List<Song> _searchSongs = new();
    private const int SuggestionsPerType = 4;

    /// <summary>One suggestion under the box.</summary>
    private sealed class SearchHit
    {
        public string Title { get; init; }
        public RecentVideo Video { get; init; }
        public Song Song { get; init; }
        public override string ToString() => Title + (Song != null ? "   ·   Song" : "   ·   Video");
    }

    private void WireSearch()
    {
        SearchBox.UpdateTextOnSelect = false;
        Popup suggestionsPopup = null;
        void FadeSuggestions(object sender, object args)
        {
            if (_uiSettings.AnimationsEnabled && suggestionsPopup?.Child is UIElement list)
                _ = Motion.Run(null, new Motion.Tween(list, "Opacity", 0, 1, 140));
        }
        SearchBox.Loaded += (_, _) =>
        {
            var popup = FindNamed<Popup>(SearchBox, "SuggestionsPopup");
            if (popup == suggestionsPopup) return;
            if (suggestionsPopup != null) suggestionsPopup.Opened -= FadeSuggestions;
            suggestionsPopup = popup;
            if (suggestionsPopup != null) suggestionsPopup.Opened += FadeSuggestions;
        };
        void EmphasizeQueryIcon(bool focused)
        {
            if (FindNamed<Button>(SearchBox, "QueryButton") is not { } query) return;
            if (_uiSettings.AnimationsEnabled && query.OpacityTransition == null)
                query.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(100) };
            query.Opacity = focused ? 1 : 0.72;
        }
        SearchBox.Loaded += (_, _) => EmphasizeQueryIcon(false);
        SearchBox.GotFocus += (_, _) => EmphasizeQueryIcon(true);
        SearchBox.LostFocus += (_, _) => EmphasizeQueryIcon(false);
        SearchBox.TextChanged += (box, args) =>
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            string query = box.Text.Trim();
            box.ItemsSource = query.Length == 0 ? null : Suggestions(query);
        };
        SearchBox.QuerySubmitted += (box, args) =>
        {
            if (args.ChosenSuggestion is SearchHit hit)
            {
                App.Event("search.open", hit.Song != null ? "song" : "video");
                box.Text = "";
                box.ItemsSource = null;
                if (hit.Song != null) OpenFile(hit.Song.Path, poster: hit.Song.Cover);
                else OpenFile(hit.Video.Path, poster: hit.Video.Thumbnail);
                return;
            }
            string query = args.QueryText.Trim();
            if (query.Length > 0) ShowSearchResults(query);
        };
    }

    /// <summary>Ctrl+F on the pages: opens the menu if it is folded to icons, then puts the cursor in the box.</summary>
    private void FocusSearch()
    {
        if (!PagesShowing()) return;
        if (Nav.DisplayMode != NavigationViewDisplayMode.Expanded && !Nav.IsPaneOpen) Nav.IsPaneOpen = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => SearchBox.Focus(FocusState.Keyboard));
    }

    /// <summary>Ctrl+F in the player: the video goes to the bottom card, then search opens.</summary>
    private async Task SearchFromPlayerAsync()
    {
        if (_editing || IsFullscreen) return;
        await CollapseToMiniAsync(true);
        FocusSearch();
    }

    private List<SearchHit> Suggestions(string query)
    {
        var words = Words(query);
        var hits = Rank(_searchVideos, v => v.Title, query, words).Take(SuggestionsPerType).Select(v => new SearchHit { Title = v.Title, Video = v }).ToList();
        hits.AddRange(Rank(_searchSongs, s => s.Title, query, words).Take(SuggestionsPerType).Select(s => new SearchHit { Title = s.Title, Song = s }));
        return hits;
    }

    private static string[] Words(string query) => query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// Every item whose name holds all the words, best first: the name starts with what was typed, then a word in
    /// the name starts with the first word typed, then the rest; alphabetical within each.
    /// </summary>
    private static IEnumerable<T> Rank<T>(IEnumerable<T> items, Func<T, string> name, string query, string[] words) =>
        items.Where(i => name(i) is { } n && words.All(w => n.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(i =>
            {
                string n = name(i);
                if (n.StartsWith(query, StringComparison.CurrentCultureIgnoreCase)) return 0;
                return n.Split(' ', '_', '-', '.').Any(part => part.StartsWith(words[0], StringComparison.CurrentCultureIgnoreCase)) ? 1 : 2;
            })
            .ThenBy(i => name(i), StringComparer.CurrentCultureIgnoreCase);

    /// <summary>Enter in the box: every match, videos as cards and songs as rows, on their own page.</summary>
    private void ShowSearchResults(string query)
    {
        var words = Words(query);
        var videos = Rank(_searchVideos, v => v.Title, query, words).Take(200).ToList();
        var songs = Rank(_searchSongs, s => s.Title, query, words).Take(500).ToList();
        SearchTitle.Text = "Search results for “" + query + "”";
        SearchContent.Children.Clear();
        if (videos.Count > 0) SearchContent.Children.Add(BuildRow("Videos", videos.Count == 1 ? "1 video" : videos.Count + " videos", videos));
        if (songs.Count > 0)
        {
            var group = new StackPanel { Spacing = 8 };
            var header = new Grid { ColumnSpacing = 10, MinHeight = 32 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(new TextBlock { Text = "Songs", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], VerticalAlignment = VerticalAlignment.Center });
            var count = new TextBlock
            {
                Text = songs.Count == 1 ? "1 song" : songs.Count + " songs", Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"], VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4),
            };
            Grid.SetColumn(count, 1); header.Children.Add(count);
            group.Children.Add(header);
            group.Children.Add(new ItemsRepeater { ItemsSource = songs, ItemTemplate = new SongRowFactory(BuildSongRow), Layout = new StackLayout { Spacing = 2 } });
            SearchContent.Children.Add(group);
        }
        if (videos.Count == 0 && songs.Count == 0)
            SearchContent.Children.Add(new TextBlock
            {
                Text = "Nothing matches “" + query + "”. Try fewer or shorter words.", TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            });
        App.Event("search.results", $"videos={videos.Count}; songs={songs.Count}");
        SearchScroll.ChangeView(null, 0, null, true);
        SelectNav("search", animate: true);
    }
}
