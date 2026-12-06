#nullable enable
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace ScreenboxTrim;

/// <summary>Always-on, local diagnostics. Every record is flushed; logging failures never crash the app.</summary>
internal sealed class DiagnosticLog : IDisposable
{
    private readonly object _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Queue<string> _recent = new();
    private readonly string _root, _session, _metadata;
    private readonly long _partLimit;
    private long _partBytes;
    private int _part;
    private bool _disposed;
    private string _media = "", _context = "starting";

    public string Folder { get; }
    public string? FilePath { get; private set; }

    private readonly bool _toDisk;

    /// <param name="toDisk">False in the installed app (Thomas, 2026-12-06: no logs stored on the PC): records stay in memory and feed only the crash report. True for scripted test runs (SCREENBOXTRIM_HOME set).</param>
    public DiagnosticLog(string root, string metadata, bool toDisk, long partLimit = 4 * 1024 * 1024)
    {
        _root = root;
        _toDisk = toDisk;
        Folder = Path.Combine(root, "Logs");
        _metadata = metadata;
        _partLimit = partLimit;
        _session = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + "-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N")[..8];
        Write("session.start", metadata);
    }

    public void SetMedia(string media) { lock (_gate) _media = media; }
    public void SetContext(string context) { lock (_gate) _context = context; }

    public void Write(string name, string message, Exception? exception = null)
    {
        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                var line = JsonSerializer.Serialize(new
                {
                    timestamp = DateTimeOffset.Now,
                    elapsedMs = Math.Round(_clock.Elapsed.TotalMilliseconds, 1),
                    processId = Environment.ProcessId,
                    threadId = Environment.CurrentManagedThreadId,
                    eventName = name,
                    message,
                    media = _media,
                    context = _context,
                    exception = exception?.ToString()
                });
                _recent.Enqueue(line);
                while (_recent.Count > 40) _recent.Dequeue();
                if (!_toDisk) return;
                if (FilePath == null || _partBytes >= _partLimit)
                {
                    Directory.CreateDirectory(Folder);
                    var nextPath = Path.Combine(Folder, "session-" + _session + "-" + (++_part).ToString("000") + ".jsonl");
                    using (new FileStream(nextPath, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite)) { }
                    FilePath = nextPath;
                    _partBytes = 0;
                }
                // Close after each record: readers such as Notepad can open the file during a live session.
                using (var writer = new StreamWriter(new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false)))
                    writer.WriteLine(line);
                _partBytes += Encoding.UTF8.GetByteCount(line) + Environment.NewLine.Length;
            }
            catch { /* Diagnostics must not turn an IO failure into an application failure. */ }
        }
    }

    public void Exception(string where, Exception? exception)
    {
        Write("exception", where, exception);
        lock (_gate)
        {
            if (_disposed) return;
            string report = $"{DateTimeOffset.Now:O} [{where}]\nSession: {_session}\nBuild: {_metadata}\nMedia: {_media}\nContext: {_context}\nSession log: {FilePath}\n{exception}\nRecent actions (up to 40):\n" + string.Join("\n", _recent) + "\n\n";
            if (!_toDisk) return;
            try { Directory.CreateDirectory(_root); File.AppendAllText(Path.Combine(_root, "crash.log"), report); } catch { }
            try { Directory.CreateDirectory(Folder); File.AppendAllText(Path.Combine(Folder, "crash-" + _session + ".txt"), report); } catch { }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            Write("session.end", "Clean shutdown");
            _disposed = true;

        }
    }
}
