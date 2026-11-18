namespace ScreenboxTrim.Engine;

/// <summary>
/// How big the video part of the compressed file is per second, against encoder quality (cq), worked out from a few
/// measured points. The size changes by a steady factor for each quality step, so the points are joined on a log scale.
/// </summary>
public sealed class SizeCurve
{
    /// <summary>Change in ln(size) per quality step when only one point is known: HEVC roughly halves every 8 steps.</summary>
    public const double DefaultSlope = 0.085;
    private const double MinSlope = 0.04, MaxSlope = 0.16;

    private readonly object _gate = new();
    private readonly SortedList<int, double> _points = new(); // cq -> ln(bytes per second)

    public int Count { get { lock (_gate) return _points.Count; } }

    public void Add(int cq, double bytesPerSecond)
    {
        if (bytesPerSecond <= 0 || double.IsNaN(bytesPerSecond) || double.IsInfinity(bytesPerSecond)) return;
        lock (_gate) _points[cq] = Math.Log(bytesPerSecond);
    }

    /// <summary>Bytes per second of video at this quality, or null when nothing has been measured yet.</summary>
    public double? BytesPerSecond(int cq)
    {
        lock (_gate)
        {
            int n = _points.Count;
            if (n == 0) return null;
            var keys = _points.Keys;
            var logs = _points.Values;
            if (n == 1) return Math.Exp(logs[0] + (keys[0] - cq) * DefaultSlope);
            if (cq <= keys[0])
                return Math.Exp(logs[0] + (keys[0] - cq) * Slope(keys[0], logs[0], keys[1], logs[1]));
            if (cq >= keys[n - 1])
                return Math.Exp(logs[n - 1] - (cq - keys[n - 1]) * Slope(keys[n - 2], logs[n - 2], keys[n - 1], logs[n - 1]));
            for (int i = 1; i < n; i++)
            {
                if (cq > keys[i]) continue;
                double share = (cq - keys[i - 1]) / (double)(keys[i] - keys[i - 1]);
                return Math.Exp(logs[i - 1] + (logs[i] - logs[i - 1]) * share);
            }
            return null;
        }
    }

    // ln(size) falls as cq rises; keep the slope in a believable range so one odd sample cannot bend the curve far
    private static double Slope(int cqA, double logA, int cqB, double logB) =>
        Math.Clamp((logA - logB) / (cqB - cqA), MinSlope, MaxSlope);
}

/// <summary>
/// Works out the compressed size for any slider position. It measures real encodes at three quality levels once
/// (the first at the level the slider is on, so the first number is a real one), then answers every other slider
/// position from the curve, instantly. The measuring goes on in the background.
/// </summary>
public sealed class SizeEstimator
{
    private readonly MediaTools _tools;
    private readonly string _source;
    private readonly MediaInfo _info;
    private readonly bool _hardware;
    private readonly SizeCurve _curve = new();
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private bool _started;
    private volatile bool _complete, _failed;

    /// <summary>Raised from a background thread whenever a point is added or the measuring ends.</summary>
    public event Action? Updated;

    public SizeEstimator(MediaTools tools, string source, MediaInfo info, bool hardware)
    {
        _tools = tools;
        _source = source;
        _info = info;
        _hardware = hardware;
    }

    /// <summary>Every planned point has been measured (or the measuring stopped).</summary>
    public bool Complete => _complete;
    /// <summary>Nothing could be measured.</summary>
    public bool Failed => _failed;
    public bool HasEstimate => _curve.Count > 0;
    public int Points => _curve.Count;

    /// <summary>The quality levels to measure, in order: the starting one, then the two that spread the curve out.</summary>
    public static int[] Plan(int firstCq)
    {
        var list = new List<int> { firstCq };
        foreach (int candidate in new[] { 38, 22, 30 })
        {
            if (list.Count == 3) break;
            if (list.All(c => Math.Abs(c - candidate) >= 4)) list.Add(candidate);
        }
        return list.ToArray();
    }

    /// <summary>Starts measuring, once. Does nothing if it already started.</summary>
    public void Start(int firstCq)
    {
        lock (_gate)
        {
            if (_started) return;
            _started = true;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _ = Task.Run(() => MeasureAsync(firstCq, token));
        }
    }

    public void Cancel()
    {
        lock (_gate) { try { _cts?.Cancel(); } catch (ObjectDisposedException) { } }
    }

    private async Task MeasureAsync(int firstCq, CancellationToken ct)
    {
        try
        {
            foreach (int cq in Plan(firstCq))
            {
                double perSecond = await _tools.MeasureVideoBytesPerSecondAsync(_source, _info, cq, _hardware, ct);
                _curve.Add(cq, perSecond);
                Updated?.Invoke();
            }
        }
        catch (OperationCanceledException) { return; }
        catch { if (_curve.Count == 0) _failed = true; }
        _complete = true;
        Updated?.Invoke();
    }

    /// <summary>The size of the compressed file at this slider position, or null until the first point is measured.</summary>
    public long? Estimate(int quality, double keptSeconds)
    {
        double? perSecond = _curve.BytesPerSecond(MediaTools.QualityToCq(quality));
        if (perSecond == null) return null;
        double audio = _info.HasAudio ? (_info.AudioBitrate > 0 ? _info.AudioBitrate : 128_000) / 8.0 * keptSeconds : 0;
        return (long)(perSecond.Value * keptSeconds + audio);
    }
}
