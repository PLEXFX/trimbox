using Microsoft.UI.Xaml.Controls;

namespace ScreenboxTrim;

// Test only (SCREENBOXTRIM_TEST_POPUPS=1, with SCREENBOXTRIM_OPEN=<throwaway clip>): opens Properties for the playing
// clip, then What's new with sample notes, each for 3 s, and logs test.popups.* lines (rows shown, edge light found).
public sealed partial class MainWindow
{
    private bool _popupsTestDone;

    private async void RunPopupsTestOnce()
    {
        if (_popupsTestDone || Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_POPUPS") != "1" || Environment.GetEnvironmentVariable("SCREENBOXTRIM_HOME") == null) return;
        _popupsTestDone = true;
        try
        {
            await Task.Delay(2500);
            int edgesBefore = _edges.Count;
            var shown = ShowPropertiesAsync(_path);
            await Task.Delay(1200);
            var grid = _propertiesOpen?.Content as Grid;
            App.Event("test.popups.properties", $"open={_propertiesOpen != null}; rows={grid?.RowDefinitions.Count}; edge={_edges.Count > edgesBefore}; text={string.Join(" | ", grid?.Children.OfType<TextBlock>().Select(t => t.Text) ?? Array.Empty<string>())}");
            await Task.Delay(1800);
            _propertiesOpen?.Hide();
            await shown;
            await Task.Delay(600);

            _settings.LatestUpdateNotes = "## 0.4.0 (2026-12-09)\n\n- Trimbox opens in about half the time it did.\n- **Properties** shows a video's size, length, picture size and codecs.\n- Double-clicking a second video opens it in the window that is already open. See [the notes](https://example.com).\n\n## 0.3.9-beta1\n\n- Restart installs the verified update without a separate installer window.";
            edgesBefore = _edges.Count;
            var notes = ShowUpdateNotesAsync();
            await Task.Delay(1200);
            App.Event("test.popups.whatsnew", $"edge={_edges.Count > edgesBefore}");
            await Task.Delay(1800);
            foreach (var popup in Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot))
                if (popup.Child is ContentDialog d) d.Hide();
            await notes;
            App.Event("test.popups", "done");
        }
        catch (Exception ex) { App.Log("popups test", ex); App.Event("test.popups", "failed"); }
    }
}
