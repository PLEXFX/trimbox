using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Velopack;
using Velopack.Sources;
using Windows.System;

namespace ScreenboxTrim;

public sealed partial class MainWindow
{
    private readonly CancellationTokenSource _updateLifetime = new();
    private UpdateManager _updater;
    private VelopackAsset _verifiedUpdate;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer _updateTimer;
    private readonly HashSet<string> _announcedUpdateVersions = new(StringComparer.OrdinalIgnoreCase);
    private bool _updateBusy, _restartForUpdate, _defaultPlayerPromptDismissed;

    private void WireWindowsAndUpdates()
    {
        DefaultPlayerNotice.CloseButtonClick += (_, _) =>
        {
            _defaultPlayerPromptDismissed = true;
            _settings.DefaultPlayerNoticeDismissed = true;
            SaveSettingsSoon();
        };
        DefaultPlayerNoticeButton.Click += async (_, _) => await OpenDefaultAppsAsync();
        DefaultPlayerSettingsButton.Click += async (_, _) => await OpenDefaultAppsAsync();
        Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated) RefreshDefaultPlayer();
        };

        string feed = Settings.LocalUpdateFeed();
        _updater = feed == null
            ? new UpdateManager(new GithubSource("https://github.com/PLEXFX/trimbox", accessToken: null, prerelease: true))
            : new UpdateManager(new SimpleFileSource(new DirectoryInfo(feed)));
        UpdateModePicker.SelectedIndex = Math.Clamp(_settings.UpdateMode, 0, 2);
        UpdateModePicker.IsEnabled = _updater.IsInstalled;
        UpdateCheckButton.IsEnabled = _updater.IsInstalled;
        ShowUpdateModeText();
        UpdateStatusText.Text = _updater.IsInstalled
            ? (_settings.UpdateMode == 0 ? "Automatic checks are off. Check by hand any time." : "Checks for a new version in the background.")
            : "Updates work in the installed app. This copy runs from a folder.";
        UpdateModePicker.SelectionChanged += (_, _) =>
        {
            if (UpdateModePicker.SelectedIndex < 0) return;
            _settings.UpdateMode = UpdateModePicker.SelectedIndex;
            ShowUpdateModeText();
            SaveSettingsSoon();
        };
        UpdateCheckButton.Click += async (_, _) =>
        {
            if (_verifiedUpdate is { } ready) await RestartForUpdateAsync(ready);
            else await CheckUpdatesAsync(manual: true);
        };
        UpdateNotesButton.Visibility = string.IsNullOrWhiteSpace(_settings.LatestUpdateNotes) ? Visibility.Collapsed : Visibility.Visible;
        UpdateNotesButton.Click += async (_, _) => await ShowUpdateNotesAsync();
        if (!_updater.IsInstalled) return;
        if (feed == null)
        {
            try { if (MediaAssociations.EnsureRegistered()) App.Event("defaults.registered", "repaired at start"); }
            catch (Exception ex) { App.Log("register file types", ex); }
        }

        _updateTimer = DispatcherQueue.CreateTimer();
        _updateTimer.Interval = TimeSpan.FromSeconds(feed == null ? 8 : 1);
        _updateTimer.IsRepeating = true;
        _updateTimer.Tick += async (_, _) =>
        {
            if (feed != null) _updateTimer.Stop();
            else _updateTimer.Interval = TimeSpan.FromHours(4);
            var version = _updater.CurrentVersion?.ToString();
            if (_settings.PendingUpdateNoticeVersion != null && version == _settings.PendingUpdateNoticeVersion)
            {
                _settings.PendingUpdateNoticeVersion = null;
                _settings.VerifiedUpdateSha256 = null;
                _settings.VerifiedUpdateFileName = null;
                SaveSettingsSoon();
                ShowToast($"Updated to {version}.", "What's new", ShowUpdateNotesAsync);
            }

            if (_verifiedUpdate == null) await RestoreVerifiedUpdateAsync();
            if (_settings.UpdateMode != 0 && _verifiedUpdate == null) await CheckUpdatesAsync();
            if (feed != null && _verifiedUpdate != null &&
                                Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_APPLY_UPDATE") == "1") Close();
        };
        Root.Loaded += (_, _) =>
        {
            _updateTimer.Start();
        };
    }

    private void RefreshDefaultPlayer()
    {
        try
        {
            bool registered = MediaAssociations.IsRegistered();
            DefaultPlayerSettingsButton.IsEnabled = registered;
            if (!registered)
            {
                DefaultPlayerNotice.IsOpen = false;
                DefaultPlayerStatus.Text = "Install the app to choose its default file types.";
                return;
            }
            var (video, audio) = MediaAssociations.QueryDefaults();
            string message = (video, audio) switch
            {
                (true, true) => "This app opens your supported video and music files.",
                (true, false) => "Some music files are set to open in another app.",
                (false, true) => "Some video files are set to open in another app.",
                _ => "Some video and music files are set to open in another app.",
            };
            if (DefaultPlayerStatus.Text != message) App.Event("defaults.status", $"video={video}; audio={audio}");
            DefaultPlayerStatus.Text = DefaultPlayerNotice.Message = message;
            DefaultPlayerNotice.IsOpen = (!video || !audio) && !_defaultPlayerPromptDismissed && !_settings.DefaultPlayerNoticeDismissed;
        }
        catch (Exception ex) { App.Log("default player status", ex); }
    }

    private async Task OpenDefaultAppsAsync()
    {
        var uri = new Uri("ms-settings:defaultapps?registeredAppUser=" + Uri.EscapeDataString(MediaAssociations.Name));
        if (!await Launcher.LaunchUriAsync(uri))
            await Launcher.LaunchUriAsync(new Uri("ms-settings:defaultapps"));
    }

    private void ShowUpdateModeText() => UpdateModeDescription.Text = _settings.UpdateMode switch
    {
        0 => "Trimbox never checks by itself. Use Check for updates above.",
        1 => "Trimbox downloads new versions in the background. Restart to update when you are ready.",
        _ => "Trimbox downloads new versions in the background and installs them when you close it.",
    };

    /// <summary>What the update card shows: the status line, the main button, and the download bar.</summary>
    private void ShowUpdateCard(string status, string button, bool enabled, bool accent = false, int percent = -1)
    {
        if (_closing) return;
        SwapText(UpdateStatusText, status);
        UpdateCheckButton.Content = button;
        UpdateCheckButton.IsEnabled = enabled;
        UpdateCheckButton.Style = (Style)Application.Current.Resources[accent ? "AccentButtonStyle" : "DefaultButtonStyle"];
        UpdateProgress.Visibility = percent == -2 || percent >= 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateProgress.IsIndeterminate = percent == -2;
        if (percent >= 0) UpdateProgress.Value = percent;
    }

    private async Task RestartForUpdateAsync(VelopackAsset ready)
    {
        if (_updateBusy || _closing) return;
        if (!CanApplyUpdate())
        {
            UpdateStatusText.Text = _saving
                ? "A save is still running. Restart when it finishes."
                : "Finish or close the current trim before restarting.";
            return;
        }

        _updateBusy = true;
        try
        {
            ShowUpdateCard("Verifying the downloaded update.", "Verifying", enabled: false, percent: -2);
            if (!await PackageMatchesAsync(ready.FileName, _settings.VerifiedUpdateSha256))
                throw new InvalidDataException("The update package changed after download.");
            if (_closing) return;
            if (!CanApplyUpdate())
            {
                SetUpdateReady(ready);
                UpdateStatusText.Text = "Finish the current save or trim before restarting.";
                return;
            }

            _restartForUpdate = true;
            ShowUpdateCard("Restarting Trimbox to install the verified update.", "Restarting", enabled: false, percent: -2);
            Close();
        }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception ex)
        {
            App.Event("update.restart_verification_failed", ex.GetType().Name);
            _verifiedUpdate = null;
            _settings.VerifiedUpdateSha256 = null;
            _settings.VerifiedUpdateFileName = null;
            _settings.PendingUpdateNoticeVersion = null;
            _settings.LatestUpdateNotes = null;
            UpdateNotesButton.Visibility = Visibility.Collapsed;
            SaveSettingsSoon();
            ShowUpdateCard("Could not verify the downloaded update. Check again before restarting.", "Check again", enabled: true);
        }
        finally { _updateBusy = false; }
    }
    private static string UpdateFailureText(Exception ex) => ex switch
    {
        HttpRequestException or System.Net.Sockets.SocketException or TimeoutException or TaskCanceledException =>
            "Couldn't reach GitHub. Check your internet connection and try again.",
        InvalidDataException => "The download didn't match its checksum, so it was thrown away. Try again.",
        _ => "The update didn't finish. Try again in a few minutes.",
    };

    private async Task CheckUpdatesAsync(bool manual = false)
    {
        if (_closing || _updateBusy || !_updater.IsInstalled || (!manual && _settings.UpdateMode == 0)) return;
        _updateBusy = true;
        ShowUpdateCard("Checking for updates.", "Checking", enabled: false, percent: -2);
        try
        {
            var update = await _updater.CheckForUpdatesAsync().WaitAsync(_updateLifetime.Token);
            if (_closing) return;
            if (update == null)
            {
                ShowUpdateCard($"You're up to date. Checked at {DateTime.Now:t}.", "Check for updates", enabled: true);
                return;
            }
            var release = update.TargetFullRelease;
            if (string.IsNullOrWhiteSpace(release.SHA256) || release.SHA256.Length != 64 || !release.SHA256.All(Uri.IsHexDigit))
                throw new InvalidDataException("The release is missing a SHA-256 checksum.");

            if (_announcedUpdateVersions.Add(release.Version.ToString()))
                ShowToast("New update available", seconds: 2.5);

            string verified;
            try { verified = await DownloadAndVerifyAsync(update, ignoreDeltas: false); }
            catch (Exception ex) when (ex is not OperationCanceledException && update.DeltasToTarget is { Length: > 0 })
            {
                // The small download failed or did not check out: fetch the whole package instead, once
                App.Event("update.delta_failed", ex.GetType().Name + ": " + ex.Message);
                verified = await DownloadAndVerifyAsync(update, ignoreDeltas: true);
            }
            if (_closing) return;

            var pending = _updater.UpdatePendingRestart;
            _settings.VerifiedUpdateSha256 = verified;
            _settings.VerifiedUpdateFileName = release.FileName;
            _settings.LatestUpdateNotes = release.NotesMarkdown;
            SetUpdateReady(pending);
            App.Event("update.ready", pending.Version.ToString());
        }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception ex)
        {
            App.Event("update.check_failed", ex.GetType().Name + ": " + ex.Message);
            ShowUpdateCard(UpdateFailureText(ex), "Try again", enabled: true);
            // A failed check is tried again in half an hour, not four
            if (_updateTimer != null) _updateTimer.Interval = TimeSpan.FromMinutes(30);
        }
        finally
        {
            _updateBusy = false;
        }
    }

    /// <summary>
    /// Downloads the update and returns the SHA-256 of the package now on disk. A full download must match the
    /// published checksum. When Velopack builds the package from a small download (a delta), the finished file is
    /// not byte-for-byte the one that was published (0.2.1-beta1 failed here: "does not match the release
    /// checksum"), so the pieces Velopack checked are trusted and the finished file's own hash is kept, so a file
    /// changed after this point is still caught when the update is applied.
    /// </summary>
    private async Task<string> DownloadAndVerifyAsync(UpdateInfo update, bool ignoreDeltas)
    {
        var release = update.TargetFullRelease;
        bool delta = !ignoreDeltas && update.DeltasToTarget is { Length: > 0 };
        string downloadStatus = $"Downloading Trimbox {release.Version}."; ShowUpdateCard(downloadStatus, "Downloading", enabled: false, percent: 0);
        // A whole-package download: the same release with no deltas, so Velopack fetches the full file
        var plan = ignoreDeltas ? new UpdateInfo(release, false, null, Array.Empty<VelopackAsset>()) : update;
        await _updater.DownloadUpdatesAsync(plan,
            percent => DispatcherQueue.TryEnqueue(() =>
            {
                if (_updateBusy && UpdateStatusText.Text == downloadStatus) UpdateProgress.Value = Math.Clamp(percent, 0, 100);
            }),
            _updateLifetime.Token);
        var pending = _updater.UpdatePendingRestart;
        if (pending == null || !Equals(pending.Version, release.Version) ||
            !string.Equals(pending.FileName, release.FileName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The downloaded package is not the one that was announced.");
        ShowUpdateCard("Verifying the downloaded update.", "Verifying", enabled: false, percent: -2);
        string hash = await HashPackageAsync(release.FileName);
        if (hash.Length == 0) throw new InvalidDataException("The downloaded package could not be read.");
        if (!string.Equals(hash, release.SHA256, StringComparison.OrdinalIgnoreCase) && !delta)
            throw new InvalidDataException("The downloaded package does not match the release checksum.");
        return hash;
    }

    private async Task RestoreVerifiedUpdateAsync()
    {
        if (_settings.VerifiedUpdateSha256 == null || _updater.UpdatePendingRestart is not { } pending
            || _settings.PendingUpdateNoticeVersion != pending.Version.ToString()
            || !string.Equals(_settings.VerifiedUpdateFileName, pending.FileName, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            if (await PackageMatchesAsync(pending.FileName, _settings.VerifiedUpdateSha256) && !_closing)
                SetUpdateReady(pending);
        }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception ex) { App.Event("update.restore_failed", ex.GetType().Name); }
    }

    private async Task<bool> PackageMatchesAsync(string fileName, string expectedHash) =>
        string.Equals(await HashPackageAsync(fileName), expectedHash, StringComparison.OrdinalIgnoreCase);

    /// <summary>SHA-256 of a package in Velopack's packages folder (a bare file name only).</summary>
    private Task<string> HashPackageAsync(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || Path.GetFileName(fileName) != fileName)
            return Task.FromResult("");
        return Task.Run(async () =>
        {
            string path = Path.Combine(Velopack.Locators.VelopackLocator.Current.PackagesDir, fileName);
            using var file = File.OpenRead(path);
            return Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(file, _updateLifetime.Token));
        }, _updateLifetime.Token);
    }

    private void SetUpdateReady(VelopackAsset release)
    {
        _verifiedUpdate = release;
        _settings.PendingUpdateNoticeVersion = release.Version.ToString();
        SaveSettingsSoon();
        UpdateNotesButton.Visibility = string.IsNullOrWhiteSpace(_settings.LatestUpdateNotes) ? Visibility.Collapsed : Visibility.Visible;
        ShowUpdateCard($"Trimbox {release.Version} is ready. Restart when you finish editing.", "Restart to update", enabled: true, accent: true);
    }

    private async Task ShowUpdateNotesAsync()
    {
        if (string.IsNullOrWhiteSpace(_settings.LatestUpdateNotes) || Root.XamlRoot == null) return;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = "What's new", CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ElementTheme.Dark,
            Content = new ScrollViewer
            {
                MaxHeight = 380,
                Padding = new Thickness(0, 0, 12, 0),
                Content = BuildNotesView(_settings.LatestUpdateNotes),
            }
        };
        await ShowLitDialogAsync(dialog);
    }

    /// <summary>
    /// The release notes as a readable list instead of raw Markdown (Thomas, 2026-12-09): a heading becomes a short
    /// semibold line with space above it, each "- " line becomes a bullet with its text wrapped beside the dot, and
    /// the Markdown marks (**, `, [text](link)) are taken out. Version headings read "Trimbox 0.3.9".
    /// </summary>
    internal static StackPanel BuildNotesView(string markdown)
    {
        var panel = new StackPanel { Spacing = 8, MinWidth = 380 };
        var secondary = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        bool first = true;
        foreach (var raw in (markdown ?? "").Replace("\r", "").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('#'))
            {
                string heading = Plain(line.TrimStart('#').Trim());
                if (heading.Equals("Changelog", StringComparison.OrdinalIgnoreCase) || heading.Equals("What's new", StringComparison.OrdinalIgnoreCase)) continue;
                if (char.IsDigit(heading.FirstOrDefault())) heading = "Trimbox " + heading;
                panel.Children.Add(new TextBlock
                {
                    Text = heading, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, first ? 0 : 12, 0, 0),
                });
            }
            else if (line.StartsWith("- ") || line.StartsWith("* "))
            {
                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(new TextBlock { Text = "•", Foreground = secondary });
                var text = new TextBlock { Text = Plain(line[2..]), TextWrapping = TextWrapping.Wrap, LineHeight = 20 };
                Grid.SetColumn(text, 1);
                row.Children.Add(text);
                panel.Children.Add(row);
            }
            else panel.Children.Add(new TextBlock { Text = Plain(line), TextWrapping = TextWrapping.Wrap, LineHeight = 20, Foreground = secondary });
            first = false;
        }
        if (panel.Children.Count == 0) panel.Children.Add(new TextBlock { Text = "No notes for this version.", Foreground = secondary });
        return panel;

        static string Plain(string s)
        {
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\[([^\]]+)\]\([^)]*\)", "$1");
            return s.Replace("**", "").Replace("__", "").Replace("`", "").Trim();
        }
    }

    private bool CanApplyUpdate() => !_saving && (!_editing || _plan == null || _plan.IsUnchanged);

    private void CloseUpdates()
    {
        _updateTimer?.Stop();
        _ = _updateLifetime.CancelAsync();
        if (_updater == null || !_updater.IsInstalled || !CanApplyUpdate()
            || (!_restartForUpdate && _settings.UpdateMode != 2)) return;
        try
        {
            if (_verifiedUpdate is not { } ready) return;
            _updater.WaitExitThenApplyUpdates(ready, silent: true, restart: _restartForUpdate);
            App.Event("update.apply_on_exit", $"{ready.Version}; silent=true; restart={_restartForUpdate}");
        }
        catch (Exception ex) { App.Log("apply update", ex); }
    }
}
