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
    private CheckedFeed _updateFeed;
    private VerifiedPackage _pinnedUpdate;
    private bool _localFeed, _startupUpdateTickElapsed;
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
            if (args.WindowActivationState != WindowActivationState.Deactivated && !_startupLibraryDeferred) RefreshDefaultPlayer();
        };

        string feed = Settings.LocalUpdateFeed();
        _localFeed = feed != null;
        _updateFeed = new CheckedFeed(_localFeed
            ? new SimpleFileSource(new DirectoryInfo(feed))
            : new GithubSource("https://github.com/PLEXFX/trimbox", null, true, new UpdateDownloader()));
        _updater = new UpdateManager(_updateFeed);
        if (!_localFeed)
        {
            var now = DateTimeOffset.UtcNow;
            var limited = UpdatePolicy.CapRetry(_settings.UpdateLimitedUntilUtc, now);
            var next = UpdatePolicy.CapRetry(_settings.NextUpdateCheckUtc, now);
            if (limited != _settings.UpdateLimitedUntilUtc || next != _settings.NextUpdateCheckUtc)
            {
                _settings.UpdateLimitedUntilUtc = limited;
                _settings.NextUpdateCheckUtc = next;
                SaveSettingsSoon();
            }
        }
        UpdateModePicker.SelectedIndex = Math.Clamp(_settings.UpdateMode, 0, 3);
        UpdateModePicker.IsEnabled = _updater.IsInstalled;
        UpdateCheckButton.IsEnabled = _updater.IsInstalled && _settings.UpdateMode != UpdatePolicy.Off;
        ShowUpdateModeText();
        UpdateStatusText.Text = _updater.IsInstalled
            ? (_settings.UpdateMode == UpdatePolicy.Off ? "Updates are disabled." : _settings.UpdateMode == UpdatePolicy.Manual ? "Check for updates by hand any time." : "Checks for a new version in the background.")
            : "Updates work in the installed app. This copy runs from a folder.";
        UpdateModePicker.SelectionChanged += (_, _) =>
        {
            if (UpdateModePicker.SelectedIndex < 0) return;
            _settings.UpdateMode = UpdateModePicker.SelectedIndex;
            if (_settings.UpdateMode == UpdatePolicy.Off)
                ShowUpdateCard("Updates are disabled.", "Check for updates", enabled: false);
            else if (_verifiedUpdate is { } ready) SetUpdateReady(ready);
            else ShowUpdateCard("Ready to check for updates.", "Check for updates", enabled: true);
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
            bool startup = !_startupUpdateTickElapsed;
            _startupUpdateTickElapsed = true;
            if (feed != null) _updateTimer.Stop();
            else _updateTimer.Interval = TimeSpan.FromHours(4);
            var version = _updater.CurrentVersion?.ToString();
            if (_settings.PendingUpdateNoticeVersion != null && version == _settings.PendingUpdateNoticeVersion)
            {
                _settings.PendingUpdateNoticeVersion = null;
                _settings.VerifiedUpdateSha256 = null;
                _settings.VerifiedUpdateFileName = null;
                SaveSettingsSoon();
                var installedNotes = _settings.LatestUpdateNotes;
                ShowToast($"Updated to {version}.", "What's new", () => ShowInstalledUpdateNotesAsync(version, installedNotes), seconds: 10);
            }

            if (_verifiedUpdate == null && !_updateBusy) await CheckUpdatesAsync(startup: startup);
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
        UpdatePolicy.Off => "Trimbox does not check for, download, or install updates.",
        UpdatePolicy.Manual => "Use Check for updates to download an update when you choose.",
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
        if (_updateBusy || _closing || _settings.UpdateMode == UpdatePolicy.Off) return;
        if (!CanApplyUpdate())
        {
            SwapText(UpdateStatusText, _saving
                ? "A save is still running. Restart when it finishes."
                : "Finish or close the current trim before restarting.");
            return;
        }

        _updateBusy = true;
        UpdateModePicker.IsEnabled = false;
        try
        {
            ShowUpdateCard("Verifying the downloaded update.", "Verifying", enabled: false, percent: -2);
            if (!HasVerifiedPackage(ready))
                throw new InvalidDataException("The update package changed after download.");
            if (_closing) return;
            if (!CanApplyUpdate())
            {
                SetUpdateReady(ready);
                SwapText(UpdateStatusText, "Finish the current save or trim before restarting.");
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
            _pinnedUpdate?.Dispose();
            _pinnedUpdate = null;
            _settings.VerifiedUpdateSha256 = null;
            _settings.VerifiedUpdateFileName = null;
            _settings.PendingUpdateNoticeVersion = null;
            _settings.LatestUpdateNotes = null;
            UpdateNotesButton.Visibility = Visibility.Collapsed;
            SaveSettingsSoon();
            ShowUpdateCard("Could not verify the downloaded update. Check again before restarting.", "Check again", enabled: true);
        }
        finally { _updateBusy = false; UpdateModePicker.IsEnabled = !_closing; }
    }

    private async Task CheckUpdatesAsync(bool manual = false, bool startup = false)
    {
        if (_closing || _updateBusy || !_updater.IsInstalled || _verifiedUpdate != null || _settings.UpdateMode == UpdatePolicy.Off) return;
        _updateBusy = true;
        UpdateModePicker.IsEnabled = false;
        try
        {
            await RestoreVerifiedUpdateAsync();
            if (_closing || _verifiedUpdate != null || !UpdatePolicy.CanCheck(_settings.UpdateMode, manual)) return;
            if (!_localFeed)
            {
                var now = DateTimeOffset.UtcNow;
                var due = UpdatePolicy.Next(manual, _settings.NextUpdateCheckUtc, _settings.UpdateLimitedUntilUtc, startup);
                if (due > now)
                {
                    if (_settings.UpdateLimitedUntilUtc > now)
                        ShowUpdateCard(UpdatePolicy.Paused(_settings.UpdateLimitedUntilUtc), "Check for updates", enabled: true);
                    return;
                }
                // Keep a fallback time for recurring checks if the current request is interrupted.
                _settings.NextUpdateCheckUtc = now + UpdatePolicy.Failed;
                SaveSettingsSoon();
            }
            ShowUpdateCard("Checking for updates.", "Checking", enabled: false, percent: -2);
            var update = await _updater.CheckForUpdatesAsync().WaitAsync(_updateLifetime.Token);
            if (_closing) return;
            if (!_localFeed)
            {
                _settings.NextUpdateCheckUtc = DateTimeOffset.UtcNow + UpdatePolicy.Normal;
                _settings.UpdateLimitedUntilUtc = default;
                SaveSettingsSoon();
            }
            if (update == null)
            {
                ShowUpdateCard($"You're up to date. Checked at {DateTime.Now:t}.", "Check for updates", enabled: true);
                return;
            }
            var release = update.TargetFullRelease;
            if (string.IsNullOrWhiteSpace(release.SHA256) || release.SHA256.Length != 64 || !release.SHA256.All(Uri.IsHexDigit))
                throw new InvalidDataException("The release is missing a SHA-256 checksum.");

            if (_settings.UpdateMode != UpdatePolicy.Automatic && _announcedUpdateVersions.Add(release.Version.ToString()))
                ShowToast("New update available", seconds: 2.5);

            ShowUpdateCard($"Downloading Trimbox {release.Version}.", "Downloading", enabled: false, percent: 0);
            // Velopack verifies the deltas and retries a failed delta as a full download itself.
            await _updater.DownloadUpdatesAsync(update,
                percent => DispatcherQueue.TryEnqueue(() =>
                {
                    if (_updateBusy && !_closing && !UpdateProgress.IsIndeterminate)
                        UpdateProgress.Value = Math.Clamp(percent, 0, 100);
                }), _updateLifetime.Token);
            if (_closing) return;
            var pending = _updater.UpdatePendingRestart;
            if (pending == null || !Equals(pending.Version, release.Version) ||
                !string.Equals(pending.FileName, release.FileName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The downloaded package is not the one that was announced.");
            ShowUpdateCard("Verifying the downloaded update.", "Verifying", enabled: false, percent: -2);
            // Reconstructed packages can legitimately differ from the published full-package bytes.
            // Cached packages without a prior trusted hash must match the full manifest instead.
            await VerifyAndStageAsync(pending, release.SHA256, _updateFeed.Rebuilt, release.NotesMarkdown);
        }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception ex)
        {
            if (_closing) return;
            App.Event("update.check_failed", UpdatePolicy.FailureDetail(ex));
            ShowUpdateCard(UpdatePolicy.Explain(ex), "Try again", enabled: true);
            if (!_localFeed)
            {
                if (ex is UpdateLimitException limit) _settings.UpdateLimitedUntilUtc = limit.Until;
                _settings.NextUpdateCheckUtc = ex is UpdateLimitException paused
                    ? paused.Until : DateTimeOffset.UtcNow + UpdatePolicy.Failed;
                SaveSettingsSoon();
            }
        }
        finally
        {
            _updateBusy = false;
            UpdateModePicker.IsEnabled = !_closing;
            if (!_closing && _startupUpdateTickElapsed && !_localFeed && _updateTimer != null && UpdatePolicy.CanCheck(_settings.UpdateMode, manual: false))
            {
                var wait = UpdatePolicy.Next(false, _settings.NextUpdateCheckUtc, _settings.UpdateLimitedUntilUtc) - DateTimeOffset.UtcNow;
                _updateTimer.Interval = wait <= TimeSpan.Zero ? UpdatePolicy.Failed
                    : wait > UpdatePolicy.Normal ? UpdatePolicy.Normal : wait;
            }
        }
    }

    private async Task RestoreVerifiedUpdateAsync()
    {
        if (_settings.VerifiedUpdateSha256 == null || _updater.UpdatePendingRestart is not { } pending
            || _settings.PendingUpdateNoticeVersion != pending.Version.ToString()
            || !string.Equals(_settings.VerifiedUpdateFileName, pending.FileName, StringComparison.OrdinalIgnoreCase)) return;
        try { await VerifyAndStageAsync(pending, _settings.VerifiedUpdateSha256, false, _settings.LatestUpdateNotes); }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception ex)
        {
            App.Event("update.restore_failed", UpdatePolicy.FailureDetail(ex));
            _settings.VerifiedUpdateSha256 = null;
            _settings.VerifiedUpdateFileName = null;
            _settings.PendingUpdateNoticeVersion = null;
            _settings.LatestUpdateNotes = null;
            UpdateNotesButton.Visibility = Visibility.Collapsed;
            SaveSettingsSoon();
        }
    }

    private bool HasVerifiedPackage(VelopackAsset ready) =>
        ready.Version.ToString() == _settings.PendingUpdateNoticeVersion &&
        _pinnedUpdate?.Matches(ready.FileName, _settings.VerifiedUpdateSha256) == true;

    private async Task VerifyAndStageAsync(VelopackAsset release, string expected, bool rebuilt, string notes)
    {
        var package = await VerifiedPackage.OpenAsync(Velopack.Locators.VelopackLocator.Current.PackagesDir,
            release.FileName, expected, rebuilt, _updateLifetime.Token,
            ex => App.Event("update.cache_evict_failed", UpdatePolicy.FailureDetail(ex)));
        if (_closing) { package.Dispose(); return; }
        // Acquire the replacement first so a same-file re-verification never leaves it unpinned.
        _pinnedUpdate?.Dispose();
        _pinnedUpdate = package;
        _verifiedUpdate = release;
        _settings.PendingUpdateNoticeVersion = release.Version.ToString();
        _settings.VerifiedUpdateSha256 = package.Hash;
        _settings.VerifiedUpdateFileName = release.FileName;
        _settings.LatestUpdateNotes = notes;
        SaveSettingsSoon();
        SetUpdateReady(release);
        App.Event("update.ready", release.Version.ToString());
    }

    private void SetUpdateReady(VelopackAsset release)
    {
        UpdateNotesButton.Visibility = string.IsNullOrWhiteSpace(_settings.LatestUpdateNotes) ? Visibility.Collapsed : Visibility.Visible;
        ShowUpdateCard(UpdatePolicy.ReadyStatus(_settings.UpdateMode, release.Version.ToString()),
            _settings.UpdateMode == UpdatePolicy.Automatic ? "Restart now" : "Restart to update", enabled: true, accent: true);
    }

    private async Task ShowInstalledUpdateNotesAsync(string version, string notes)
    {
        if (string.IsNullOrWhiteSpace(notes) && !_localFeed)
        {
            var releaseUrl = new Uri("https://github.com/PLEXFX/trimbox/releases/tag/v" + Uri.EscapeDataString(version));
            try { if (await Launcher.LaunchUriAsync(releaseUrl)) return; }
            catch (Exception ex) { App.Log("open update notes", ex); }
        }
        await ShowUpdateNotesDialogAsync(notes ?? "", $"What's new in Trimbox {version}");
    }

    private Task ShowUpdateNotesAsync() => string.IsNullOrWhiteSpace(_settings.LatestUpdateNotes)
        ? Task.CompletedTask
        : ShowUpdateNotesDialogAsync(_settings.LatestUpdateNotes, "What's new");

    private async Task ShowUpdateNotesDialogAsync(string notes, string title)
    {
        if (Root.XamlRoot == null) return;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = title, CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ElementTheme.Dark,
            Content = new ScrollViewer
            {
                MaxHeight = 380,
                Padding = new Thickness(0, 0, 12, 0),
                Content = BuildNotesView(notes),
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
        try
        {
            if (_updater == null || !_updater.IsInstalled || !CanApplyUpdate()
                || !UpdatePolicy.CanApply(_settings.UpdateMode, _restartForUpdate)) return;
            if (_verifiedUpdate is not { } ready || !HasVerifiedPackage(ready)) return;
            _updater.WaitExitThenApplyUpdates(ready, silent: true, restart: _restartForUpdate);
            App.Event("update.apply_on_exit", $"{ready.Version}; silent=true; restart={_restartForUpdate}");
        }
        catch (Exception ex) { App.Log("apply update", ex); }
        finally { _pinnedUpdate?.Dispose(); }
    }
}
