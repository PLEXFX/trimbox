using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ScreenboxTrim;

internal static class MediaAssociations
{
    internal const string Name = "Trimbox";
    private const string AppKey = @"Software\PLEXFX\Trimbox";
    private const string Classes = @"Software\Classes";
    private const string RegisteredApplications = @"Software\RegisteredApplications";
    private const string VideoId = AppIdentity.Id + ".Video";
    private const string AudioId = AppIdentity.Id + ".Audio";

    public static (bool Video, bool Audio) QueryDefaults()
    {
        var registration = (IAssociationRegistration)Activator.CreateInstance(
            Type.GetTypeFromCLSID(new Guid("591209c7-767b-42b2-9fba-44ee4615f2c7"), throwOnError: true));
        try
        {
            bool IsDefault(string extension, string progId) =>
                registration.QueryCurrentDefault(extension, 0, 1, out string current) == 0 &&
                string.Equals(current, progId, StringComparison.OrdinalIgnoreCase);
            return (MediaFolder.VideoExtensions.All(extension => IsDefault(extension, VideoId)),
                MediaFolder.AudioExtensions.All(extension => IsDefault(extension, AudioId)));
        }
        finally { Marshal.ReleaseComObject(registration); }
    }

    public static bool IsRegistered() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\RegisteredApplications", Name, null) is string;

    [ComImport, Guid("4e530b0a-e611-4c77-a3ac-9031d022281b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAssociationRegistration
    {
        [PreserveSig]
        int QueryCurrentDefault([MarshalAs(UnmanagedType.LPWStr)] string association, int associationType,
            int associationLevel, [MarshalAs(UnmanagedType.LPWStr)] out string progId);
    }

    /// <summary>
    /// The program Windows should start for a file. Installed, Velopack's launcher sits above the "current" folder
    /// and survives updates; it is named after the app title (Trimbox.exe), not after the main exe. 0.2.0-beta1
    /// pointed at ScreenboxTrim.exe in that folder, which does not exist, so Windows left the app out of its
    /// "Open with" and Default apps lists (Thomas, 2026-12-05). Windows hides an app whose command file is missing.
    /// </summary>
    private static string Executable()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        if (current.Name.Equals("current", StringComparison.OrdinalIgnoreCase) && current.Parent != null)
        {
            string launcher = Path.Combine(current.Parent.FullName, Name + ".exe");
            if (File.Exists(launcher)) return launcher;
            string main = Path.Combine(current.FullName, "ScreenboxTrim.exe");
            if (File.Exists(main)) return main;
        }
        return Environment.ProcessPath ?? throw new InvalidOperationException("The app executable path is unavailable.");
    }

    /// <summary>True when the saved registration is complete and points at a program that exists.</summary>
    private static bool IsCurrent()
    {
        string executable = Executable();
        using var user = Registry.CurrentUser;
        using (var registered = user.OpenSubKey(RegisteredApplications))
            if (registered?.GetValue(Name) as string != AppKey + @"\Capabilities") return false;
        using (var capabilities = user.OpenSubKey(AppKey + @"\Capabilities"))
            if (capabilities?.GetValue("ApplicationName") as string != Name) return false;
        foreach (var (progId, extensions) in new[] { (VideoId, MediaFolder.VideoExtensions), (AudioId, MediaFolder.AudioExtensions) })
        {
            using var command = user.OpenSubKey($@"{Classes}\{progId}\shell\open\command");
            if (command?.GetValue("") as string != $"\"{executable}\" \"%1\"") return false;
            foreach (string extension in extensions)
            {
                using var openWith = user.OpenSubKey($@"{Classes}\{extension}\OpenWithProgids");
                if (openWith?.GetValue(progId) == null) return false;
            }
        }
        return File.Exists(executable);
    }

    /// <summary>
    /// Writes the registration again when it is missing or wrong (the install hook did not run, an older version
    /// wrote a bad path, or something cleaned the keys). Called when an installed copy starts.
    /// </summary>
    public static bool EnsureRegistered()
    {
        if (IsCurrent()) return false;
        Register();
        return true;
    }

    public static void Register()
    {
        string executable = Executable();

        using var user = Registry.CurrentUser;
        using var capabilities = user.CreateSubKey(AppKey + @"\Capabilities");
        capabilities.SetValue("ApplicationName", Name);
        capabilities.SetValue("ApplicationDescription", "Play videos and music with Trimbox.");
        capabilities.SetValue("ApplicationIcon", $"\"{executable}\",0");
        using var fileAssociations = capabilities.CreateSubKey("FileAssociations");

        RegisterFiles(user, fileAssociations, VideoId, "Trimbox video", MediaFolder.VideoExtensions, executable);
        RegisterFiles(user, fileAssociations, AudioId, "Trimbox audio", MediaFolder.AudioExtensions, executable);

        using var registered = user.CreateSubKey(RegisteredApplications);
        registered.SetValue(Name, AppKey + @"\Capabilities");
        NotifyShell();
    }

    public static void Unregister()
    {
        using var user = Registry.CurrentUser;
        using var registered = user.OpenSubKey(RegisteredApplications, writable: true);
        registered?.DeleteValue(Name, throwOnMissingValue: false);
        user.DeleteSubKeyTree(AppKey + @"\Capabilities", throwOnMissingSubKey: false);

        RemoveFiles(user, VideoId, MediaFolder.VideoExtensions);
        RemoveFiles(user, AudioId, MediaFolder.AudioExtensions);
        NotifyShell();
    }

    private static void RegisterFiles(RegistryKey user, RegistryKey associations, string progId, string description,
        IEnumerable<string> extensions, string executable)
    {
        using var prog = user.CreateSubKey($@"{Classes}\{progId}");
        prog.SetValue("", description);
        using var icon = prog.CreateSubKey("DefaultIcon");
        icon.SetValue("", $"\"{executable}\",0");
        using var command = prog.CreateSubKey(@"shell\open\command");
        command.SetValue("", $"\"{executable}\" \"%1\"");

        foreach (string extension in extensions)
        {
            associations.SetValue(extension, progId);
            using var openWith = user.CreateSubKey($@"{Classes}\{extension}\OpenWithProgids");
            openWith.SetValue(progId, Array.Empty<byte>(), RegistryValueKind.None);
        }
    }

    private static void RemoveFiles(RegistryKey user, string progId, IEnumerable<string> extensions)
    {
        foreach (string extension in extensions)
        {
            using var openWith = user.OpenSubKey($@"{Classes}\{extension}\OpenWithProgids", writable: true);
            openWith?.DeleteValue(progId, throwOnMissingValue: false);
        }
        user.DeleteSubKeyTree($@"{Classes}\{progId}", throwOnMissingSubKey: false);
    }

    private static void NotifyShell() => SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);
}
