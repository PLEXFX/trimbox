using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace ScreenboxTrim;

// Test only (SCREENBOXTRIM_TEST_PAGES=1): walks the batch 4 page work without a mouse and logs test.pages.* lines:
// the Home buttons and their lit edges, the Videos chips and their sliding fill, folding a folder, search
// suggestions and results, the Music page, opening a clip from a Home card (it should grow out of the card), and a
// play bar rearrange. Point SCREENBOXTRIM_HOME at a test data folder whose videos folder holds throwaway clips.
public sealed partial class MainWindow
{
    private void StartPagesTest()
    {
        if (Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_PAGES") != "1") return;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(4);
        timer.IsRepeating = false;
        timer.Tick += async (t, _) => { t.Stop(); try { await RunPagesTestAsync(); } catch (Exception ex) { App.Log("test.pages", ex); } };
        timer.Start();
    }

    private static void Press(Button button) => new ButtonAutomationPeer(button).Invoke();

    private async Task RunPagesTestAsync()
    {
        void Log(string name, string text) => App.Event("test.pages." + name, text);
        int navEdges = _edges.Count(e => e.Element is NavigationViewItem);
        if (navEdges != 4) throw new InvalidOperationException($"Expected four navigation edges, found {navEdges}.");
        Log("home", $"actions={HomeActions.Children.Count}; navEdges={navEdges}; openEdge={_edges.Any(e => e.Element == OpenFilesButton)}; folderEdge={_edges.Any(e => e.Element == VideosFolderButton)}; rows={HomeRows.Children.Count}; continue={ContinueDetail.Text}");

        Press(HomeVideosButton);
        await Task.Delay(500);
        var chips = FolderChips.Children.OfType<Button>().ToList();
        double ChipX(Button c) => c.TransformToVisual(FolderChips).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
        var shift = (Microsoft.UI.Xaml.Media.TranslateTransform)ChipHighlight.RenderTransform;
        Log("videos", $"page={_page}; chips={chips.Count}; fill={ChipHighlight.Opacity}; fillX={shift.X:0}; fillW={ChipHighlight.Width:0}; firstX={(chips.Count > 0 ? ChipX(chips[0]) : -1):0}; firstW={(chips.Count > 0 ? chips[0].ActualWidth : -1):0}");
        if (chips.Count > 1)
        {
            Press(chips[1]);
            await Task.Delay(60);
            Log("chip_mid", $"fillX={shift.X:0}; target={ChipX(chips[1]):0}; groupsOpacity={VideoGroups.Opacity:0.00}");
            await Task.Delay(300);
            Log("chip_end", $"fillX={shift.X:0}; fillW={ChipHighlight.Width:0}; target={ChipX(chips[1]):0}; targetW={chips[1].ActualWidth:0}; groupsOpacity={VideoGroups.Opacity:0.00}");
            Press(chips[0]);
            await Task.Delay(300);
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
        Press(card);
        await Task.Delay(2500);
        Log("open", $"path={System.IO.Path.GetFileName(_path)}; mini={_mini}; shell={Shell.Visibility}; openFrom={_openFrom.HasValue}");
        if (PlayButton.Content is not Grid playFeedback || EditToggle.Content is not Grid trimFeedback)
            throw new InvalidOperationException("Playback buttons are missing the hover feedback surface.");
        Log("player_feedback", $"play={playFeedback.Opacity}; trim={trimFeedback.Opacity}");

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
