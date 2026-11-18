namespace ScreenboxTrim.Engine;

public enum SaveKind { Cut, Compress }
public enum SaveStage { Working, Checking, Replacing, Saving }

public sealed record SaveProgress(SaveStage Stage, double Fraction, string Message);

/// <summary>
/// What to save. For a cut, <see cref="Keep"/> holds the ranges to keep. For compression, <see cref="Quality"/> is 1 to 100.
/// <see cref="Mode"/> defaults to Copy: the edit is saved beside the original and the original is left alone.
/// </summary>
public sealed record SaveRequest(string Source, SaveKind Kind, IReadOnlyList<Piece>? Keep = null, int Quality = 60, bool Hardware = true,
    SaveMode Mode = SaveMode.Copy);

/// <summary>
/// Runs a save from start to finish: write a temporary file next to the original and check it. Then, by mode:
/// Copy gives it its own name beside the original; Replace swaps it in and sends the old file to the Recycle Bin;
/// ReplacePermanently swaps it in and deletes the old file (only after Thomas chose that). The original is untouched until the check passes.
/// </summary>
public sealed class Saver
{
    private readonly MediaTools _tools;
    public Saver(MediaTools tools) => _tools = tools;

    /// <param name="keyframes">Keyframe times of the source, used to work out how long a stream-copy cut will really be.</param>
    /// <param name="beforeReplace">Called right before a replace, so the player can let go of the file (it cannot be recycled while open). Not called for a copy.</param>
    public async Task<SwapResult> RunAsync(SaveRequest request, IReadOnlyList<double>? keyframes,
        IProgress<SaveProgress>? progress, CancellationToken ct, Func<Task>? beforeReplace = null)
    {
        var source = request.Source;
        if (!File.Exists(source)) throw new FileNotFoundException("The video is no longer there.", source);
        var info = await _tools.ProbeAsync(source, ct);
        long srcSize = new FileInfo(source).Length;

        var dir = Path.GetDirectoryName(source)!;
        var stem = Path.GetFileNameWithoutExtension(source);
        string ext = request.Kind == SaveKind.Compress ? MediaTools.CompressedExtension(source) : Path.GetExtension(source);
        string temp = Path.Combine(dir, "." + stem + ".screenbox-trim" + ext);
        string target = request.Mode == SaveMode.Copy ? FileSwap.CopyName(source, ext) : Path.Combine(dir, stem + ext);

        // A different extension means a new file name; never overwrite or recycle a file that is already there.
        if (!string.Equals(target, source, StringComparison.OrdinalIgnoreCase) && File.Exists(target))
            throw new IOException($"A file named \"{Path.GetFileName(target)}\" is already in this folder.");

        // Replace must really go to the Recycle Bin. Find out now, before minutes of work, never at the swap.
        if (request.Mode == SaveMode.Replace)
        {
            var check = FileSwap.CheckRecycleBin(source);
            if (check != BinCheck.Ok) throw new RecycleBinUnavailableException(check);
        }

        try
        {
            var free = new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace;
            if (free < srcSize + 64L * 1024 * 1024)
                throw new IOException($"There is not enough free space next to the video (about {srcSize / 1_000_000} MB needed).");

            double expected;
            if (request.Kind == SaveKind.Cut)
            {
                var ranges = SnapRanges(request.Keep ?? throw new ArgumentException("Nothing to keep."), keyframes, info.Duration);
                expected = ranges.Sum(r => r.Length);
                var p = new Progress<double>(f => progress?.Report(new SaveProgress(SaveStage.Working, f, "Cutting")));
                await _tools.CutAsync(source, ranges, temp, p, ct);
            }
            else
            {
                expected = info.Duration;
                var p = new Progress<double>(f => progress?.Report(new SaveProgress(SaveStage.Working, f, "Compressing")));
                await _tools.CompressAsync(source, request.Quality, temp, info.Duration, request.Hardware, p, ct);
            }

            ct.ThrowIfCancellationRequested();
            progress?.Report(new SaveProgress(SaveStage.Checking, 1, "Checking the new file"));
            var tolerance = request.Kind == SaveKind.Cut ? Math.Max(1.5, expected * 0.01) : Math.Max(1.0, expected * 0.005);
            var (ok, message) = await _tools.VerifyAsync(temp, expected, tolerance, ct);
            if (!ok) throw new InvalidDataException(message + " Your original was not changed.");

            ct.ThrowIfCancellationRequested();
            if (request.Mode == SaveMode.Copy)
            {
                progress?.Report(new SaveProgress(SaveStage.Saving, 1, "Saving the copy"));
                File.Move(temp, target);
                return new SwapResult(source, target, srcSize, new FileInfo(target).Length, SaveMode.Copy);
            }
            progress?.Report(new SaveProgress(SaveStage.Replacing, 1, "Replacing the original"));
            if (beforeReplace != null) await beforeReplace();
            bool permanent = request.Mode == SaveMode.ReplacePermanently;
            return await Task.Run(() => FileSwap.Replace(source, temp, target, permanent), CancellationToken.None);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            throw;
        }
    }

    /// <summary>A stream copy starts at the keyframe at or before each start. Return the ranges as they will really be cut.</summary>
    public static IReadOnlyList<Piece> SnapRanges(IReadOnlyList<Piece> keep, IReadOnlyList<double>? keyframes, double duration)
    {
        var result = new List<Piece>();
        foreach (var r in keep)
        {
            double start = r.Start, end = Math.Min(r.End, duration);
            if (keyframes is { Count: > 0 })
            {
                int lo = 0, hi = keyframes.Count;
                while (lo < hi) { int mid = (lo + hi) / 2; if (keyframes[mid] <= start + 1e-6) lo = mid + 1; else hi = mid; }
                start = lo == 0 ? keyframes[0] : keyframes[lo - 1];
                start = Math.Max(0, start); // some files start at a slightly negative time
            }
            if (result.Count > 0 && start <= result[^1].End + 1e-6)
                result[^1] = new Piece(result[^1].Start, Math.Max(result[^1].End, end));
            else
                result.Add(new Piece(start, end));
        }
        return result;
    }
}
