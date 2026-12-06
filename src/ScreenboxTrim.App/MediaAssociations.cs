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

    public static void Register()
    {
        // Velopack runs hooks from current. The root launcher survives updates.
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        string executable = current.Name.Equals("current", StringComparison.OrdinalIgnoreCase) && current.Parent != null
            ? Path.Combine(current.Parent.FullName, "ScreenboxTrim.exe")
            : Environment.ProcessPath ?? throw new InvalidOperationException("The app executable path is unavailable.");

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
