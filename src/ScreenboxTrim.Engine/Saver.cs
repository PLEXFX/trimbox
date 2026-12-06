namespace ScreenboxTrim.Engine;

/// <summary>CutAndCompress: the kept parts, compressed, as one new file in one step (Thomas, 2026-12-05, Spec v11).</summary>
public enum SaveKind { Cut, Compress, CutAndCompress }
public enum SaveStage { Working, Checking, Replacing, Saving }

public sealed record SaveProgress(SaveStage Stage, double Fraction, string Message);

/// <summary>
/// What to save. For a cut, <see cref="Keep"/> holds the ranges to keep. For compression, <see cref="Quality"/> is 1 to 100.
/// <see cref="Mode"/> defaults to Copy: the edit is saved beside the original and the original is left alone.
/// </summary>
public sealed record SaveRequest(string Source, SaveKind Kind, IReadOnlyList<Piece>? Keep = null, int Quality = 60, bool Hardware = true,
    SaveMode Mode = SaveMode.Copy, bool Social = false);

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
        if (request.Social) request = request with { Mode = SaveMode.Copy };
        var source = request.Source;
        if (!File.Exists(source)) throw new FileNotFoundException("The video is no longer there.", source);
        var info = await _tools.ProbeAsync(source, ct);
        long srcSize = new FileInfo(source).Length;

        var dir = Path.GetDirectoryName(source)!;
        var stem = Path.GetFileNameWithoutExtension(source);
        bool compress = request.Kind is SaveKind.Compress or SaveKind.CutAndCompress;
        string ext = compress && !request.Social ? MediaTools.CompressedExtension(source) : Path.GetExtension(source);
        string temp = Path.Combine(dir, "." + stem + ".screenbox-trim" + ext);
        // Cut and compress: the lossless cut goes to its own hidden file first, then that is compressed into temp
        string cutTemp = Path.Combine(dir, "." + stem + ".screenbox-trim-cut" + Path.GetExtension(source));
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
            // Cut and compress holds the cut and the compressed file at once, so it needs room for both
            long needed = (request.Kind == SaveKind.CutAndCompress ? 2 * srcSize : srcSize) + 64L * 1024 * 1024;
            if (free < needed)
                throw new IOException($"There is not enough free space next to the video (about {needed / 1_000_000} MB needed).");

            double expected;
            if (request.Kind == SaveKind.Cut)
            {
                var ranges = SnapRanges(request.Keep ?? throw new ArgumentException("Nothing to keep."), keyframes, info.Duration);
                expected = ranges.Sum(r => r.Length);
                var p = new Progress<double>(f => progress?.Report(new SaveProgress(SaveStage.Working, f, "Cutting")));
                await _tools.CutAsync(source, ranges, temp, p, ct);
            }
            else if (request.Kind == SaveKind.CutAndCompress)
            {
                // One bar for both: the cut is a fast stream copy (first 10%), the compress is the long part
                const double cutShare = 0.1;
                var ranges = SnapRanges(request.Keep ?? throw new ArgumentException("Nothing to keep."), keyframes, info.Duration);
                expected = ranges.Sum(r => r.Length);
                var cutProgress = new Progress<double>(f => progress?.Report(new SaveProgress(SaveStage.Working, f * cutShare, "Cutting")));
                await _tools.CutAsync(source, ranges, cutTemp, cutProgress, ct);
                ct.ThrowIfCancellationRequested();
                var (cutOk, cutMessage) = await _tools.VerifyAsync(cutTemp, expected, Math.Max(1.5, expected * 0.01), ct);
                if (!cutOk) throw new InvalidDataException(cutMessage + " Your original was not changed.");
                var packProgress = new Progress<double>(f => progress?.Report(new SaveProgress(SaveStage.Working, cutShare + f * (1 - cutShare), "Compressing")));
                if (request.Social)
                    await _tools.CompressSocialAsync(cutTemp, temp, await _tools.ProbeAsync(cutTemp, ct), request.Hardware, packProgress, ct);
                else
                    await _tools.CompressAsync(cutTemp, request.Quality, temp, expected, request.Hardware, packProgress, ct);
                try { File.Delete(cutTemp); } catch { }
            }
            else
            {
                expected = info.Duration;
                var p = new Progress<double>(f => progress?.Report(new SaveProgress(SaveStage.Working, f, "Compressing")));
                if (request.Social)
                    await _tools.CompressSocialAsync(source, temp, info, request.Hardware, p, ct);
                else
                    await _tools.CompressAsync(source, request.Quality, temp, info.Duration, request.Hardware, p, ct);
            }

            ct.ThrowIfCancellationRequested();
            progress?.Report(new SaveProgress(SaveStage.Checking, 1, "Checking the new file"));
            var tolerance = request.Kind != SaveKind.Compress ? Math.Max(1.5, expected * 0.01) : Math.Max(1.0, expected * 0.005);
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
            try { if (File.Exists(cutTemp)) File.Delete(cutTemp); } catch { }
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
