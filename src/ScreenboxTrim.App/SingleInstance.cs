using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace ScreenboxTrim;

/// <summary>
/// One Trimbox at a time (2026-12-09). Before, a second video double-clicked in File Explorer started a whole second
/// app; each copy saved its settings when it closed, so the last one closed wiped the other's Recent list and resume
/// spots. Now the second start hands its file to the running window over a named pipe and quits, which is also far
/// faster than starting the app again. Keyed on the data folder, so test runs (SCREENBOXTRIM_HOME) stay separate.
/// </summary>
internal static class SingleInstance
{
    private static Mutex _mutex;
    private static readonly object Gate = new();
    private static readonly List<string> Waiting = new();
    private static Action<string> _open;
    private static CancellationTokenSource _stop;

    private static string Name
    {
        get
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(App.DataDir.ToLowerInvariant()));
            return "Trimbox-" + Convert.ToHexString(hash)[..16];
        }
    }

    /// <summary>
    /// True when another Trimbox is already running and took the file (or was just brought to the front): this
    /// process should quit. False means this is the first one; it starts listening for later starts.
    /// </summary>
    public static bool HandOff(string[] args)
    {
        string name = Name;
        try { _mutex = new Mutex(true, @"Local\" + name, out bool first); if (first) { Listen(name); return false; } }
        catch (Exception) { return false; }

        string file = args.Length > 0 && File.Exists(args[0]) ? Path.GetFullPath(args[0]) : "";
        try
        {
            // Lets the running window come to the front; Windows only allows that when the starting app agrees
            AllowSetForegroundWindow(-1);
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(3000);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false));
            writer.WriteLine(file);
            writer.Flush();
            return true;
        }
        // The other one did not answer (it is closing, or stuck): start normally instead of losing the file
        catch (Exception) { return false; }
    }

    /// <summary>The window is ready: files that arrived while it was starting open now, later ones as they come.</summary>
    public static void OnOpen(Action<string> open)
    {
        List<string> early;
        lock (Gate) { _open = open; early = Waiting.ToList(); Waiting.Clear(); }
        foreach (var file in early) open(file);
    }

    /// <summary>The window is closing: later starts become a new Trimbox instead of handing their file to this one.</summary>
    public static void Stop()
    {
        lock (Gate) _open = null;
        _stop?.Cancel();
        try { _mutex?.ReleaseMutex(); } catch { }
    }

    private static void Listen(string name)
    {
        _stop = new CancellationTokenSource();
        var token = _stop.Token;
        var thread = new Thread(() =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    server.WaitForConnectionAsync(token).GetAwaiter().GetResult();
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    string file = (reader.ReadLine() ?? "").Trim();
                    Action<string> open;
                    lock (Gate) { open = _open; if (open == null) Waiting.Add(file); }
                    open?.Invoke(file);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { App.Event("instance.pipe_failed", ex.GetType().Name); Thread.Sleep(200); }
            }
        }) { IsBackground = true, Name = "Trimbox single instance" };
        thread.Start();
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
