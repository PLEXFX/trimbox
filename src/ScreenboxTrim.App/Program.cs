using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Velopack;

namespace ScreenboxTrim;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--prepare-vlc-cache")
        {
            Environment.SetEnvironmentVariable("VLC_PLUGIN_PATH", null);
            LibVLCSharp.Shared.Core.Initialize();
            using var vlc = new LibVLCSharp.Shared.LibVLC("--reset-plugins-cache");
            var cache = Path.Combine(AppContext.BaseDirectory, "libvlc", "win-x64", "plugins", "plugins.dat");
            return File.Exists(cache) && new FileInfo(cache).Length > 0 ? 0 : 1;
        }

        bool testUpdate = Settings.LocalUpdateFeed() != null;
        VelopackApp.Build()
            .SetAutoApplyOnStartup(false)
            .OnAfterInstallFastCallback(_ => { if (!testUpdate) MediaAssociations.Register(); })
            .OnAfterUpdateFastCallback(_ => { if (!testUpdate) MediaAssociations.Register(); })
            .OnBeforeUninstallFastCallback(_ => { if (!testUpdate) MediaAssociations.Unregister(); })
            .Run();

        // Trimbox is already open: hand it this file and quit (SingleInstance.cs)
        if (SingleInstance.HandOff(args)) return 0;

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new App();
        });
        return 0;
    }
}
