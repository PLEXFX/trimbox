using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace ScreenboxTrim;

// Test only (SCREENBOXTRIM_TEST_PAGES=1): walks the batch 4 page work without a mouse and logs test.pages.* lines:
// the Home buttons and their lit edges, the Videos folder selection and accent fill, folding a folder, search
// suggestions and results, the Music page, opening a clip from a Home card (it should grow out of the card), and a
// play bar rearrange. Point SCREENBOXTRIM_HOME at a test data folder whose videos folder holds throwaway clips.
public sealed partial class MainWindow
{
    private void StartPagesTest()
    {
        if (Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_PAGES") != "1") return;
        RoutedEventHandler loaded = null;
        loaded = async (_, _) =>
        {
            Root.Loaded -= loaded;
            try { await Task.Delay(1800); await RunPagesTestAsync(); }
            catch (Exception ex) { App.Log("test.pages", ex); }
        };
        Root.Loaded += loaded;
    }

    private static void Press(Button button) => new ButtonAutomationPeer(button).Invoke();

    private static IEnumerable<T> AllOf<T>(DependencyObject root) where T : DependencyObject
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (node is T match) yield return match;
            int n = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < n; i++) queue.Enqueue(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i));
        }
    }

    /// <summary>Where a card's info line (length, size, date) starts, measured from the top of its card.</summary>
    private static double InfoTop(TextBlock title)
    {
        if ((title.Parent as FrameworkElement)?.Parent is not StackPanel text || text.Children.Count < 2) return -1;
        DependencyObject node = text;
        while (node != null && node is not Button) node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node);
        return node is Button card ? text.Children[1].TransformToVisual(card).TransformPoint(new Windows.Foundation.Point(0, 0)).Y : -1;
    }

    /// <summary>Where a page's title text starts, measured from the window's top.</summary>
    private double TitleTop(FrameworkElement page, string text)
    {
        var title = AllOf<TextBlock>(page).FirstOrDefault(t => t.Text == text && t.FontSize >= 30 && t.ActualHeight > 0);
        return title == null ? -1 : title.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
    }

    private async Task RunPagesTestAsync()
    {
        void Log(string name, string text) => App.Event("test.pages." + name, text);
        int navEdges = _edges.Count(e => e.Element is NavigationViewItem);
        if (navEdges != 0) throw new InvalidOperationException($"Expected no navigation edges, found {navEdges}.");
        Log("home", $"split={OpenSplit.Visibility}; menuItems={OpenMenu.Items.Count}; navEdges={navEdges}; openEdge={_edges.Any(e => e.Element == OpenSplit)}; folderEdge={_edges.Any(e => e.Element == VideosFolderButton)}; rows={HomeRows.Children.Count}");

        double homeTitleY = TitleTop(HomePage, "Home");
        // Spec v10: every edge light reaches about half as far as before
        Log("v10_edges", "reach=" + string.Join(",", _edges.Select(e => e.Reach).Distinct().OrderBy(r => r)));

        SelectNav("videos", animate: true);
        await Task.Delay(500);
        // Spec v10: the Videos title sits at the same height as Home's, and the tabs are the stock WinUI ones
        Log("v10_titles", $"home={homeTitleY:0.0}; videos={TitleTop(VideosPage, "Videos"):0.0}");
        var cards = FolderChips.Children.OfType<Button>().ToList();
        bool foldersTab = ReferenceEquals(VideosNav.SelectedItem, VideoFoldersItem);
        if (_page != "videos" || !foldersTab || FolderChips.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Videos did not open on folder cards.");
        Log("videos", $"page={_page}; folders={cards.Count}; foldersSelected={foldersTab}");
        if (cards.Count > 0)
        {
            Press(cards[0]);
            if (_folderFilter == null || VideoFoldersBack.Visibility != Visibility.Visible || VideoGroups.Visibility != Visibility.Visible)
                throw new InvalidOperationException("Opening a folder did not show its videos.");
            Press(VideoFoldersBack);
        }
        // Picking the tab runs the same selection handler a click does
        VideosNav.SelectedItem = AllVideosItem;
        await Task.Delay(150);
        if (!ReferenceEquals(VideosNav.SelectedItem, AllVideosItem) || !_allVideos || VideoGroups.Visibility != Visibility.Visible)
            throw new InvalidOperationException("All videos did not show the library.");
        await Task.Delay(400);
        Log("v10_video_cards", "titles=" + string.Join(" | ", AllOf<TextBlock>(VideoGroups).Where(t => t.MaxLines == 2 && t.ActualHeight > 0).Select(t => $"{t.Text}:titleBox={(t.Parent as FrameworkElement)?.ActualHeight:0};infoTop={InfoTop(t):0}").Distinct()));
        // Spec v11 card A: the length is a tag on the picture's bottom right; the line under the title is size and date
        Log("v11_card_a", string.Join(" | ", AllOf<Button>(HomeRows).Concat(AllOf<Button>(VideoGroups)).Where(b => ReferenceEquals(b.Tag, CardMark) && b.ActualWidth > 0).Take(4).Select(b =>
        {
            var tag = AllOf<Border>(b).FirstOrDefault(x => x.Child is TextBlock { FontSize: 12 } && x.HorizontalAlignment == HorizontalAlignment.Right);
            var info = AllOf<TextBlock>(b).FirstOrDefault(t => t.Text.Contains('·'));
            var picture = tag?.Parent as FrameworkElement;
            var at = tag != null && picture != null ? tag.TransformToVisual(picture).TransformPoint(default) : default;
            return $"tag={(tag?.Child as TextBlock)?.Text}; tagVisible={tag?.Visibility}; tagRight={picture?.ActualWidth - at.X - tag?.ActualWidth:0}; tagBottom={picture?.ActualHeight - at.Y - tag?.ActualHeight:0}; info={info?.Text}";
        })));
        {
            var indicator = FindNamed<FrameworkElement>(AllVideosItem, "SelectionIndicator");
            var oldIndicator = FindNamed<FrameworkElement>(VideoFoldersItem, "SelectionIndicator");
            var unselected = FindNamed<ContentPresenter>(VideoFoldersItem, "ContentPresenter");
            Log("v10_tabs", $"indicatorWidth={indicator?.ActualWidth:0}; indicatorOpacity={indicator?.Opacity:0.00}; oldIndicatorOpacity={oldIndicator?.Opacity:0.00}; "
                + $"unselectedText={(unselected?.Foreground as Microsoft.UI.Xaml.Media.SolidColorBrush)?.Color}; selectedText={(FindNamed<ContentPresenter>(AllVideosItem, "ContentPresenter")?.Foreground as Microsoft.UI.Xaml.Media.SolidColorBrush)?.Color}");
        }
        if (VideoGroups.Children.FirstOrDefault() is StackPanel row && row.Children[0] is Grid header && header.Children[0] is Button fold && row.Children[1] is Grid host)
        {
            double before = host.ActualHeight;
            Press(fold);
            await Task.Delay(80);
            Log("fold_mid", $"height={host.Height:0}; before={before:0}");
            await Task.Delay(300);
            Log("fold_end", $"visible={host.Visibility}; height={host.ActualHeight:0}");
            Press(fold);
            await Task.Delay(400);
            Log("unfold_end", $"visible={host.Visibility}; height={host.ActualHeight:0}; before={before:0}; heightValue={host.Height}");
        }
        else Log("fold", "no group found");

        string word = _searchVideos.FirstOrDefault()?.Title?.Split(' ').FirstOrDefault() ?? "src";
        var suggestions = Suggestions(word);
        Log("suggest", $"query={word}; hits={suggestions.Count}; first={suggestions.FirstOrDefault()}");
        FocusSearch();
        await Task.Delay(200);
        SearchBox.ItemsSource = suggestions;
        SearchBox.IsSuggestionListOpen = true;
        await Task.Delay(180);
        var popup = FindNamed<Microsoft.UI.Xaml.Controls.Primitives.Popup>(SearchBox, "SuggestionsPopup");
        Log("search_popup", $"open={popup?.IsOpen}; opacity={popup?.Child?.Opacity}; focus={FindNamed<Button>(SearchBox, "QueryButton")?.Opacity}");
        SearchBox.IsSuggestionListOpen = false;
        ShowSearchResults(word);
        await Task.Delay(500);
        Log("results", $"page={_page}; title={SearchTitle.Text}; groups={SearchContent.Children.Count}; navSelected={Nav.SelectedItem != null}");
        ShowSearchResults("zzqqxx nothing");
        await Task.Delay(200);
        Log("results_empty", $"groups={SearchContent.Children.Count}; text={(SearchContent.Children.FirstOrDefault() as TextBlock)?.Text}");

        SelectNav("music", animate: true);
        await Task.Delay(400);
        var musicFolders = MusicFolders.Children.OfType<Button>().ToList();
        Log("music", $"page={_page}; home={HomePage.Visibility}; videos={VideosPage.Visibility}; search={SearchPage.Visibility}; searchOpacity={SearchPage.Opacity}; folderCards={musicFolders.Count}");
        if (musicFolders.Count > 1)
        {
            Press(musicFolders[1]);
            await Task.Delay(180);
            var visibleSongs = ((IEnumerable<Song>)SongList.ItemsSource).ToList();
            if (visibleSongs.Count == 0 || visibleSongs.Any(s => !string.Equals(Path.GetDirectoryName(s.Path), musicFolders[1].Tag as string, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Music folder card did not filter the visible tracks.");
            Press(musicFolders[0]);
            await Task.Delay(180);
            if (!ReferenceEquals(SongList.ItemsSource, _searchSongs))
                throw new InvalidOperationException("All songs did not restore the full library.");
            Log("music_filter", $"filtered={visibleSongs.Count}; all={_searchSongs.Count}");
        }

        SelectNav("home", animate: true);
        await Task.Delay(600);
        Button card = null;
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(HomeRows);
        while (queue.Count > 0 && card == null)
        {
            var node = queue.Dequeue();
            if (node is Button { Tag: var tag } b && ReferenceEquals(tag, CardMark) && b.ActualWidth > 0
                && b.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0)) is var at && at.X >= 0 && at.Y >= 0 && at.Y < Root.ActualHeight) { card = b; break; }
            int n = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < n; i++) queue.Enqueue(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i));
        }
        if (card == null) { Log("open", "no card"); return; }
        // Spec v10: every card title takes two lines of space, so the info lines line up
        Log("v10_cards", "titleHeights=" + string.Join(",", AllOf<Button>(HomeRows).Where(b => ReferenceEquals(b.Tag, CardMark) && b.ActualWidth > 0)
            .Select(b => AllOf<TextBlock>(b).FirstOrDefault(t => t.MaxLines == 2)).Where(t => t != null).Select(t => $"box={(t.Parent as FrameworkElement)?.ActualHeight:0};infoTop={InfoTop(t):0}").Distinct()));
        Press(card);
        await Task.Delay(2500);
        Log("open", $"path={System.IO.Path.GetFileName(_path)}; mini={_mini}; shell={Shell.Visibility}; openFrom={_openFrom.HasValue}");
        if (PlayButton.Content is not Grid playFeedback || EditToggle.Content is not Grid trimFeedback)
            throw new InvalidOperationException("Playback buttons are missing the hover feedback surface.");
        Log("player_feedback", $"play={playFeedback.Opacity}; trim={trimFeedback.Opacity}");

        // Spec v10: volume and auto play icons swap softly; the 3 dots turn upright while the menu is open
        int volumeBefore = (int)VolumeSlider.Value;
        SetVolume(volumeBefore > 50 ? 20 : 90);
        await Task.Delay(30);
        double volumeMid = (VolumeIcon.RenderTransform as Microsoft.UI.Xaml.Media.ScaleTransform)?.ScaleX ?? -1;
        await Task.Delay(250);
        Log("v10_volume", $"midScale={volumeMid:0.00}; endScale={(VolumeIcon.RenderTransform as Microsoft.UI.Xaml.Media.ScaleTransform)?.ScaleX:0.00}; opacity={VolumeIcon.Opacity:0.00}");
        SetVolume(volumeBefore);
        string modeBefore = _settings.PlayMode;
        CyclePlayMode();
        await Task.Delay(30);
        double repeatMid = (RepeatIcon.RenderTransform as Microsoft.UI.Xaml.Media.ScaleTransform)?.ScaleX ?? -1;
        await Task.Delay(250);
        Log("v10_repeat", $"midScale={repeatMid:0.00}; endScale={(RepeatIcon.RenderTransform as Microsoft.UI.Xaml.Media.ScaleTransform)?.ScaleX:0.00}");
        while (_settings.PlayMode != modeBefore) CyclePlayMode();
        ShowControls();
        ShowMoreMenu(MoreButton, null);
        await Task.Delay(60);
        double dotsMid = (AllOf<FontIcon>(MoreButton).FirstOrDefault()?.RenderTransform as Microsoft.UI.Xaml.Media.RotateTransform)?.Angle ?? -1;
        await Task.Delay(300);
        double dotsOpen = (AllOf<FontIcon>(MoreButton).FirstOrDefault()?.RenderTransform as Microsoft.UI.Xaml.Media.RotateTransform)?.Angle ?? -1;
        foreach (var open in Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot))
            if (open.Child is FrameworkElement child && FindPresenter(child) is MenuFlyoutPresenter) open.IsOpen = false;
        await Task.Delay(300);
        double dotsClosed = (AllOf<FontIcon>(MoreButton).FirstOrDefault()?.RenderTransform as Microsoft.UI.Xaml.Media.RotateTransform)?.Angle ?? -1;
        Log("v10_dots", $"mid={dotsMid:0}; open={dotsOpen:0}; closed={dotsClosed:0}");

        // Rearrange: drop the volume slider as a narrower window would, then put it back
        SlideRearranged(() => VolumeSlider.Visibility = Visibility.Collapsed);
        await Task.Delay(0);
        Log("rearrange_mid", $"volumeButtonTranslation={VolumeButton.Translation.X:0.0}");
        await Task.Delay(400);
        Log("rearrange_end", $"volumeButtonTranslation={VolumeButton.Translation.X:0.0}");
        SlideRearranged(UpdateCompactLabels);
        await Task.Delay(400);
        Log("done", $"slider={VolumeSlider.Visibility}; sliderOpacity={VolumeSlider.Opacity}");
    }
}
