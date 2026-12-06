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
        UpdateStatusText.Text = _updater.IsInstalled ? "Check for a newer version." : "Install the app to receive updates.";
        UpdateModePicker.SelectionChanged += (_, _) =>
        {
            if (UpdateModePicker.SelectedIndex < 0) return;
            _settings.UpdateMode = UpdateModePicker.SelectedIndex;
            SaveSettingsSoon();
        };
        UpdateCheckButton.Click += async (_, _) =>
        {
            if (_verifiedUpdate != null)
            {
                if (!CanApplyUpdate())
                {
                    UpdateStatusText.Text = "Finish saving or close Trim before restarting.";
                    return;
                }
                _restartForUpdate = true;
                Close();
            }
            else await CheckUpdatesAsync(manual: true);
        };
        UpdateNotesButton.Visibility = string.IsNullOrWhiteSpace(_settings.LatestUpdateNotes) ? Visibility.Collapsed : Visibility.Visible;
        UpdateNotesButton.Click += async (_, _) => await ShowUpdateNotesAsync();
        if (!_updater.IsInstalled) return;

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
                Telemetry.Track("updated");
            }

            if (_verifiedUpdate == null) await RestoreVerifiedUpdateAsync();
            if (_settings.UpdateMode != 0 && _verifiedUpdate == null) await CheckUpdatesAsync();
            if (feed != null && _verifiedUpdate != null &&
                Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_APPLY_UPDATE") == "1") Close();
        };
        Root.Loaded += (_, _) => _updateTimer.Start();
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

    private async Task CheckUpdatesAsync(bool manual = false)
    {
        if (_closing || _updateBusy || !_updater.IsInstalled || (!manual && _settings.UpdateMode == 0)) return;
        _updateBusy = true;
        UpdateCheckButton.IsEnabled = false;
        UpdateStatusText.Text = "Checking for updates…";
        try
        {
            var update = await _updater.CheckForUpdatesAsync().WaitAsync(_updateLifetime.Token);
            if (_closing) return;
            if (update == null)
            {
                UpdateStatusText.Text = "You're up to date.";
                return;
            }
            var release = update.TargetFullRelease;
            if (string.IsNullOrWhiteSpace(release.SHA256) || release.SHA256.Length != 64 || !release.SHA256.All(Uri.IsHexDigit))
                throw new InvalidDataException("The release is missing a SHA-256 checksum.");
            UpdateStatusText.Text = $"Downloading {release.Version}…";
            await _updater.DownloadUpdatesAsync(update, cancelToken: _updateLifetime.Token);
            if (_closing) return;
            var pending = _updater.UpdatePendingRestart;
            if (pending == null || !Equals(pending.Version, release.Version) ||
                !string.Equals(pending.FileName, release.FileName, StringComparison.OrdinalIgnoreCase) ||
                !await PackageMatchesAsync(release.FileName, release.SHA256))
                throw new InvalidDataException("The downloaded package does not match the release checksum.");
            if (_closing) return;

            _settings.VerifiedUpdateSha256 = release.SHA256;
            _settings.VerifiedUpdateFileName = release.FileName;
            _settings.LatestUpdateNotes = release.NotesMarkdown;
            SetUpdateReady(pending);
            App.Event("update.ready", pending.Version.ToString());
        }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception ex)
        {
            App.Event("update.check_failed", ex.GetType().Name + ": " + ex.Message);
            if (!_closing) UpdateStatusText.Text = "Updates are unavailable right now.";
        }
        finally
        {
            _updateBusy = false;
            if (!_closing) UpdateCheckButton.IsEnabled = true;
        }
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

    private Task<bool> PackageMatchesAsync(string fileName, string expectedHash)
    {
        if (string.IsNullOrWhiteSpace(fileName) || Path.GetFileName(fileName) != fileName)
            return Task.FromResult(false);
        return Task.Run(async () =>
        {
            string path = Path.Combine(Velopack.Locators.VelopackLocator.Current.PackagesDir, fileName);
            using var file = File.OpenRead(path);
            string hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(file, _updateLifetime.Token));
            return string.Equals(hash, expectedHash, StringComparison.OrdinalIgnoreCase);
        }, _updateLifetime.Token);
    }

    private void SetUpdateReady(VelopackAsset release)
    {
        _verifiedUpdate = release;
        _settings.PendingUpdateNoticeVersion = release.Version.ToString();
        SaveSettingsSoon();
        UpdateNotesButton.Visibility = string.IsNullOrWhiteSpace(_settings.LatestUpdateNotes) ? Visibility.Collapsed : Visibility.Visible;
        UpdateStatusText.Text = $"{release.Version} is ready to install.";
        UpdateCheckButton.Content = "Restart to update";
    }

    private async Task ShowUpdateNotesAsync()
    {
        if (string.IsNullOrWhiteSpace(_settings.LatestUpdateNotes) || Root.XamlRoot == null) return;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = "What's new", CloseButtonText = "Close",
            Content = new ScrollViewer
            {
                MaxHeight = 360,
                Content = new TextBlock { Text = _settings.LatestUpdateNotes, TextWrapping = TextWrapping.Wrap },
            }
        };
        await dialog.ShowAsync();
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
            _updater.WaitExitThenApplyUpdates(ready, silent: !_restartForUpdate, restart: _restartForUpdate);
            App.Event("update.apply_on_exit", ready.Version.ToString());
        }
        catch (Exception ex) { App.Log("apply update", ex); }
    }
}
