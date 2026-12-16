namespace ScreenboxTrim.Engine;

/// <summary>One stretch of the video between two cut points.</summary>
public readonly record struct CutPiece(double Start, double End, bool Keep)
{
    public double Length => End - Start;
}

/// <summary>
/// The editor's model: the video split at cut points into pieces, each kept or removed.
/// Pure logic with undo and redo, so it can be tested without any window.
/// </summary>
public sealed class CutPlan
{
    private const double Epsilon = 0.05; // seconds; cut points closer than this count as the same point

    private sealed record Snapshot(double[] Cuts, bool[] Keeps);

    private readonly List<double> _cuts = new();   // interior cut points, sorted
    private readonly List<bool> _keeps = new();    // one per piece (cuts.Count + 1)
    private readonly Stack<Snapshot> _undo = new();
    private readonly Stack<Snapshot> _redo = new();
    private IReadOnlyList<CutPiece>? _pieces;
    private IReadOnlyList<double> _keyframes = Array.Empty<double>();

    public double Duration { get; }

    public CutPlan(double duration)
    {
        if (duration <= 0) throw new ArgumentOutOfRangeException(nameof(duration));
        Duration = duration;
        _keeps.Add(true);
    }

    public event Action? Changed;

    // ---------- reading ----------

    public IReadOnlyList<CutPiece> Pieces
    {
        get
        {
            if (_pieces != null) return _pieces;
            var list = new List<CutPiece>(_keeps.Count);
            double start = 0;
            for (int i = 0; i < _keeps.Count; i++)
            {
                double end = i < _cuts.Count ? _cuts[i] : Duration;
                list.Add(new CutPiece(start, end, _keeps[i]));
                start = end;
            }
            return _pieces = list;
        }
    }

    public IReadOnlyList<double> Cuts => _cuts;
    public int PieceCount => _keeps.Count;
    public bool HasKeyframes => _keyframes.Count > 0;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>True when nothing was cut or removed, so there is nothing to save.</summary>
    public bool IsUnchanged => _keeps.All(k => k);

    public double KeptDuration => Pieces.Where(p => p.Keep).Sum(p => p.Length);
    public double RemovedDuration => Duration - KeptDuration;
    public int KeptCount => _keeps.Count(k => k);

    /// <summary>Kept pieces with neighbours joined, as the ranges that will be copied.</summary>
    public IReadOnlyList<Piece> KeptRanges()
    {
        var result = new List<Piece>();
        foreach (var p in Pieces)
        {
            if (!p.Keep) continue;
            if (result.Count > 0 && Math.Abs(result[^1].End - p.Start) < 1e-6)
                result[^1] = new Piece(result[^1].Start, p.End);
            else
                result.Add(new Piece(p.Start, p.End));
        }
        return result;
    }

    public int IndexAt(double time)
    {
        int i = 0;
        while (i < _cuts.Count && time >= _cuts[i]) i++;
        return i;
    }

    // ---------- keyframes ----------

    public void SetKeyframes(IReadOnlyList<double> keyframes)
    {
        _keyframes = keyframes;
        AlignEarlyCuts();
        Changed?.Invoke();
    }

    // Never merge two early cuts or discard a section when the scan arrives.
    // An ambiguous point remains editable, but cannot be exported.
    public bool Verified => HasKeyframes && _pending == null &&
        _cuts.All(t => Math.Abs(SnapToKeyframe(t) - t) < 1e-6);

    private void AlignEarlyCuts()
    {
        if (!HasKeyframes || _cuts.Count == 0) return;
        var aligned = _cuts.Select(SnapToKeyframe).ToArray();
        for (int i = 0; i < aligned.Length; i++)
        {
            double previous = i == 0 ? 0 : aligned[i - 1];
            if (aligned[i] - previous < Epsilon || Duration - aligned[i] < Epsilon) return;
        }
        _cuts.Clear();
        _cuts.AddRange(aligned);
        _pieces = null;
    }

    /// <summary>The keyframe closest to <paramref name="time"/>, or the time itself when none are known.</summary>
    public double SnapToKeyframe(double time)
    {
        if (_keyframes.Count == 0) return Math.Clamp(time, 0, Duration);
        int idx = LowerBound(_keyframes, time);
        double best = _keyframes[Math.Min(idx, _keyframes.Count - 1)];
        if (idx > 0 && Math.Abs(_keyframes[idx - 1] - time) <= Math.Abs(best - time)) best = _keyframes[idx - 1];
        return Math.Clamp(best, 0, Duration);
    }

    /// <summary>The keyframe at or before <paramref name="time"/> (what a stream copy really starts from).</summary>
    public double KeyframeAtOrBefore(double time)
    {
        if (_keyframes.Count == 0) return time;
        int idx = LowerBound(_keyframes, time + 1e-6);
        return idx == 0 ? _keyframes[0] : _keyframes[idx - 1];
    }

    public double NextKeyframe(double time)
    {
        if (_keyframes.Count == 0) return Math.Min(Duration, time + 1);
        int idx = LowerBound(_keyframes, time + Epsilon);
        return idx < _keyframes.Count ? _keyframes[idx] : Duration;
    }

    public double PreviousKeyframe(double time)
    {
        if (_keyframes.Count == 0) return Math.Max(0, time - 1);
        int idx = LowerBound(_keyframes, time - Epsilon);
        return idx > 0 ? _keyframes[idx - 1] : 0;
    }

    private static int LowerBound(IReadOnlyList<double> sorted, double value)
    {
        int lo = 0, hi = sorted.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (sorted[mid] < value) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    // ---------- editing ----------

    /// <summary>Cuts at the keyframe nearest to <paramref name="time"/>. Returns the cut point used, or null if it was not possible.</summary>
    public double? Split(double time)
    {
        if (time <= Epsilon || time >= Duration - Epsilon) return null;
        double t = SnapToKeyframe(time);
        if (t <= Epsilon || t >= Duration - Epsilon) return null;
        foreach (var c in _cuts) if (Math.Abs(c - t) < Epsilon) return null;

        Push();
        int index = IndexAt(t);
        bool keep = _keeps[index];
        _cuts.Insert(index, t);
        _keeps.Insert(index + 1, keep); // both halves start with the state of the piece that was split
        Commit();
        return t;
    }

    public void SetKeep(int index, bool keep)
    {
        if (index < 0 || index >= _keeps.Count || _keeps[index] == keep) return;
        // Never allow removing every piece: there would be nothing to save.
        if (!keep && _keeps.Count(k => k) <= 1) return;
        Push();
        _keeps[index] = keep;
        Commit();
    }

    public void ToggleKeep(int index)
    {
        if (index < 0 || index >= _keeps.Count) return;
        SetKeep(index, !_keeps[index]);
    }

    /// <summary>Removes the cut point between a piece and the next one.</summary>
    public void MergeWithNext(int index)
    {
        if (index < 0 || index >= _cuts.Count) return;
        Push();
        bool keep = _keeps[index] || _keeps[index + 1]; // merging never silently drops footage
        _cuts.RemoveAt(index);
        _keeps.RemoveAt(index + 1);
        _keeps[index] = keep;
        Commit();
    }

    // ---------- dragging a cut point (one undo step per drag) ----------

    private Snapshot? _pending;

    public void BeginGesture() => _pending = Capture();

    public void EndGesture()
    {
        if (_pending != null && (!_pending.Cuts.SequenceEqual(_cuts) || !_pending.Keeps.SequenceEqual(_keeps)))
        {
            _undo.Push(_pending);
            _redo.Clear();
        }
        bool changed = _pending != null && (!_pending.Cuts.SequenceEqual(_cuts) || !_pending.Keeps.SequenceEqual(_keeps));
        _pending = null;
        if (changed) Changed?.Invoke();
    }

    /// <summary>Rolls back an interrupted drag without creating an undo entry.</summary>
    public void CancelGesture()
    {
        if (_pending == null) return;
        Restore(_pending);
        _pending = null;
        Changed?.Invoke();
    }

    /// <summary>
    /// The earliest and latest time the edge being dragged may take, measured from the gesture's original state
    /// (only after <see cref="BeginGesture"/>). The edge can reach the video's start or end only when it is an outer edge;
    /// it can never reach a neighbouring cut, because that would leave a piece with no length.
    /// </summary>
    public (double Lo, double Hi)? EdgeLimits(int index, bool start)
    {
        if (_pending == null || index < 0 || index >= _pending.Keeps.Length) return null;
        var original = _pending;
        double pieceStart = index == 0 ? 0 : original.Cuts[index - 1];
        double pieceEnd = index == original.Cuts.Length ? Duration : original.Cuts[index];
        double lo = start ? (index <= 1 ? 0 : original.Cuts[index - 2]) : pieceStart;
        double hi = start ? pieceEnd : (index + 1 >= original.Cuts.Length ? Duration : original.Cuts[index + 1]);
        return (lo, hi);
    }

    /// <summary>Adjusts a selected piece's edge from the gesture's original state.
    /// Moving an outer edge inward makes a complementary piece outside it; dragging back restores it.
    /// Returns the selected piece's new index and the snapped edge time.</summary>
    public (int Index, double Time)? MovePieceEdgeLive(int index, bool start, double time)
    {
        var limits = EdgeLimits(index, start);
        if (limits == null) return null;
        var original = _pending!;
        (double lo, double hi) = limits.Value;
        bool outer = start ? index == 0 : index == original.Cuts.Length;
        bool canRestoreStart = start && (outer || (index == 1 && original.Keeps[index] && !original.Keeps[0]));
        bool canRestoreEnd = !start && (outer || (index == original.Cuts.Length - 1 && original.Keeps[index] && !original.Keeps[^1]));
        bool restoreStart = canRestoreStart && time <= Epsilon;
        bool restoreEnd = canRestoreEnd && time >= Duration - Epsilon;
        double t = restoreStart ? 0 : restoreEnd ? Duration : SnapToKeyframe(Math.Clamp(time, lo, hi));
        if (t <= lo + Epsilon && !(outer && start) && !restoreStart) return null;
        if (t >= hi - Epsilon && !(outer && !start) && !restoreEnd) return null;
        var cuts = original.Cuts.ToList();
        var keeps = original.Keeps.ToList();
        int selected = index;
        if (outer && start)
        {
            if (t > Epsilon) { cuts.Insert(0, t); keeps.Insert(0, !keeps[0]); selected++; }
            else t = 0;
        }
        else if (outer)
        {
            if (t < Duration - Epsilon) { cuts.Add(t); keeps.Add(!keeps[^1]); }
            else t = Duration;
        }
        else if (restoreStart)
        {
            cuts.RemoveAt(0);
            keeps.RemoveAt(0);
            selected--;
        }
        else if (restoreEnd)
        {
            cuts.RemoveAt(cuts.Count - 1);
            keeps.RemoveAt(keeps.Count - 1);
        }
        else cuts[start ? index - 1 : index] = t;
        if (!_cuts.SequenceEqual(cuts) || !_keeps.SequenceEqual(keeps))
        {
            Restore(new Snapshot(cuts.ToArray(), keeps.ToArray()));
            Commit();
        }
        return (selected, t);
    }

    /// <summary>Moves a cut point to the keyframe nearest <paramref name="time"/>, staying between its neighbours.</summary>
    public double? MoveCutLive(int index, double time)
    {
        if (index < 0 || index >= _cuts.Count) return null;
        double lo = index == 0 ? 0 : _cuts[index - 1];
        double hi = index == _cuts.Count - 1 ? Duration : _cuts[index + 1];
        double t = SnapToKeyframe(Math.Clamp(time, lo, hi));
        if (t <= lo + Epsilon || t >= hi - Epsilon) return null;
        if (Math.Abs(t - _cuts[index]) < 1e-9) return t;
        _cuts[index] = t;
        Commit();
        return t;
    }

    public void Reset()
    {
        if (_cuts.Count == 0 && IsUnchanged) return;
        Push();
        _cuts.Clear();
        _keeps.Clear();
        _keeps.Add(true);
        Commit();
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        _redo.Push(Capture());
        Restore(_undo.Pop());
        AlignEarlyCuts();
        Changed?.Invoke();
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        _undo.Push(Capture());
        Restore(_redo.Pop());
        AlignEarlyCuts();
        Changed?.Invoke();
    }

    private Snapshot Capture() => new(_cuts.ToArray(), _keeps.ToArray());

    private void Restore(Snapshot s)
    {
        _pieces = null;
        _cuts.Clear(); _cuts.AddRange(s.Cuts);
        _keeps.Clear(); _keeps.AddRange(s.Keeps);
    }

    private void Push()
    {
        _undo.Push(Capture());
        _redo.Clear();
    }

    private void Commit() { _pieces = null; Changed?.Invoke(); }
}
