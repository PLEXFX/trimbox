using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32;

namespace ScreenboxTrim;

/// <summary>
/// Gives the app a name Windows can show. An unpackaged program has no app identity, so the Windows media pop-up
/// (and the lock screen) said "Unknown app". The fix is an app ID (AppUserModelID) that the running process and
/// its Start menu shortcut share: Windows finds the shortcut with the same ID and shows its name and icon. The
/// installer's shortcut has no ID, so the app adds it to its own shortcut on start. A registry entry with the
/// same ID gives a display name as a backup.
/// </summary>
internal static class AppIdentity
{
    /// <summary>Stays the same through the Trimbox rename, so Windows keeps recognising the app.</summary>
    public const string Id = "PLEXFX.Trimbox";
    private const string DisplayName = "Screenbox Trim";

    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SetCurrentProcessExplicitAppUserModelID([MarshalAs(UnmanagedType.LPWStr)] string appId);

    /// <summary>Call first thing, before any window or media controls exist.</summary>
    public static void Apply()
    {
        try { SetCurrentProcessExplicitAppUserModelID(Id); }
        catch (Exception ex) { App.Log("app id", ex); return; }
        Task.Run(() =>
        {
            RegisterName();
            FixShortcut();
        });
    }

    private static void RegisterName()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + Id);
            if (key.GetValue("DisplayName") as string != DisplayName) key.SetValue("DisplayName", DisplayName);
        }
        catch (Exception ex) { App.Log("app id name", ex); }
    }

    /// <summary>Adds the ID to the Start menu shortcut Install.bat made, only when that shortcut opens this exe.</summary>
    private static void FixShortcut()
    {
        string link = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), DisplayName + ".lnk");
        if (!File.Exists(link)) return;
        object shell = null;
        try
        {
            shell = new CShellLink();
            ((IPersistFile)shell).Load(link, 2 /* STGM_READWRITE */);
            var target = new StringBuilder(1024);
            ((IShellLinkW)shell).GetPath(target, target.Capacity, IntPtr.Zero, 0);
            if (!string.Equals(Path.GetFullPath(target.ToString()), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return;
            var store = (IPropertyStore)shell;
            var key = AppUserModelIdKey;
            string current = null;
            if (store.GetValue(ref key, out var existing) == 0)
            {
                if (existing.Type == 31 /* VT_LPWSTR */) current = Marshal.PtrToStringUni(existing.Pointer);
                PropVariantClear(ref existing);
            }
            if (current == Id) return;
            var value = new PropVariant { Type = 31, Pointer = Marshal.StringToCoTaskMemUni(Id) };
            try
            {
                Marshal.ThrowExceptionForHR(store.SetValue(ref key, ref value));
                Marshal.ThrowExceptionForHR(store.Commit());
            }
            finally { PropVariantClear(ref value); }
            ((IPersistFile)shell).Save(link, true);
            App.Event("app.id", "Added the app ID to the Start menu shortcut");
        }
        catch (Exception ex) { App.Log("app id shortcut", ex); }
        finally { if (shell != null) Marshal.ReleaseComObject(shell); }
    }

    private static PropertyKey AppUserModelIdKey => new() { FormatId = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), PropertyId = 5 };

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class CShellLink { }

    /// <summary>Only the first method is declared; the rest of IShellLinkW is not needed.</summary>
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, IntPtr findData, uint flags);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    /// <summary>PROPVARIANT as used here: a type tag and a pointer (24 bytes on x64).</summary>
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr Pointer;
    }
}
