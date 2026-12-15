using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ScreenboxTrim;

// Test only (SCREENBOXTRIM_TEST_PANE=1): closes and opens the left menu twice on Home and records, every frame, where
// the page and the bottom player's left edge are. Logs test.pane.close / test.pane.open with the path and two checks:
// backward steps (the page moving the wrong way, the jitter Thomas saw) and the largest jump in one frame.
// The window is made wide enough for the menu's docked (Expanded) mode first.
public sealed partial class MainWindow
{
    private void StartPaneTest()
    {
        if (Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_PANE") != "1") return;
        RoutedEventHandler loaded = null;
        loaded = async (_, _) =>
        {
            Root.Loaded -= loaded;
            try { await Task.Delay(1500); await RunPaneTestAsync(); }
            catch (Exception ex) { App.Log("test.pane", ex); }
        };
        Root.Loaded += loaded;
    }

    private async Task RunPaneTestAsync()
    {
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1400, 900));
        await Task.Delay(600);
        App.Event("test.pane.mode", $"mode={Nav.DisplayMode}; open={Nav.IsPaneOpen}");
        if (Nav.DisplayMode != NavigationViewDisplayMode.Expanded) return;
        // A collapsed mini bar skips the storyboard and gives a meaningless alignment reading.
        var originalVisibility = MiniBar.Visibility;
        PlaceMiniBar();
        MiniBar.Visibility = Visibility.Visible;
        await Task.Delay(150);
        for (int round = 0; round < 2; round++)
        {
            foreach (bool open in new[] { false, true })
            {
                var path = new List<double>();
                var bar = new List<double>();
                void Sample(object s, object e)
                {
                    path.Add(HomeContent.TransformToVisual(Root).TransformPoint(default).X);
                    bar.Add(MiniBar.Margin.Left + ((Microsoft.UI.Xaml.Media.TranslateTransform)MiniBar.RenderTransform).X);
                }
                Sample(null, null);
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += Sample;
                Nav.IsPaneOpen = open;
                await Task.Delay(450);
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= Sample;
                int backward = 0;
                double biggest = 0;
                double direction = Math.Sign(path[^1] - path[0]);
                for (int i = 1; i < path.Count; i++)
                {
                    double step = path[i] - path[i - 1];
                    if (Math.Sign(step) == -direction && Math.Abs(step) > 0.5) backward++;
                    biggest = Math.Max(biggest, Math.Abs(step));
                }
                double gap = 0;
                for (int i = 0; i < Math.Min(path.Count, bar.Count); i++) gap = Math.Max(gap, Math.Abs((path[i] - path[^1]) - (bar[i] - bar[^1])));
                App.Event(open ? "test.pane.open" : "test.pane.close",
                    $"round={round}; frames={path.Count}; from={path[0]:0}; to={path[^1]:0}; backward={backward}; biggestStep={biggest:0}; barOffPage={gap:0}; path={string.Join(",", path.Select(x => x.ToString("0")))}");
                await Task.Delay(250);
            }
        }
        MiniBar.Visibility = originalVisibility;
        App.Event("test.pane.done", "ok");
    }
}
