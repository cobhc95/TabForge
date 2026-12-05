using System.Runtime.InteropServices;

namespace TabForge.Services.Fingering;

// Owns: choosing string and fret for pitch-only notes over a whole line (design D section 4): a beam Viterbi over (shape, hand position)
//   states per event, a backward pass for confidence, and the choice between candidate tunings. Pure and deterministic; no statics, no caches.
// Does not own: reading a track (TrackFingering), shapes (FingeringShapes) and costs (FingeringCost).
// Tests: FingeringLineTests, FingeringChordTests, FingeringConfidenceTests.
public static class FingeringEngine
{
    /// <summary>A silence this long (quarter notes) frees the hand: the events after it are solved on their own.</summary>
    private const double SegmentGap = 4.0;
    private const int WideBeamLimit = 100_000;

    /// <summary>Writes string and fret into every note of <paramref name="events"/> (String -1 where no string fits), plus each event's
    /// confidence; a start that is not a number is read as 0. Never throws on musical input; <paramref name="check"/> may throw to cancel
    /// and is called in the long loops.</summary>
    public static void Solve(Fretboard board, IReadOnlyList<FingerEvent> events, FingeringOptions options, Action? check = null) =>
        SolveCore(board, events, options, check);

    /// <summary>The index of the candidate neck the events are easiest to play on (notes that fit nowhere weigh heavily); ties go to the
    /// earlier candidate. The events are not changed.</summary>
    public static int ChooseTuning(IReadOnlyList<Fretboard> candidates, IReadOnlyList<FingerEvent> events, FingeringOptions options,
        Action? check = null)
    {
        var best = 0;
        var bestCost = double.PositiveInfinity;
        for (var c = 0; c < candidates.Count; c++)
        {
            check?.Invoke();
            var copy = events.Select(e => new FingerEvent { Start = e.Start, Notes = (FingerNote[])e.Notes.Clone() }).ToArray();
            var cost = SolveCore(candidates[c], copy, options, check);
            if (cost < bestCost) { bestCost = cost; best = c; }
        }
        return best;
    }

    /// <summary>Solves and returns the total cost of the chosen fingering.</summary>
    internal static double SolveCore(Fretboard board, IReadOnlyList<FingerEvent> events, FingeringOptions options, Action? check)
    {
        foreach (var e in events) { e.Confidence = 0; e.Flagged = false; if (!double.IsFinite(e.Start)) e.Start = 0; }
        var order = Enumerable.Range(0, events.Count).OrderBy(i => events[i].Start).ThenBy(i => i).Select(i => events[i]).ToArray();
        if (order.Length == 0) return 0;
        var style = options.Style == FingeringStyle.Auto ? AutoStyle(board, order) : options.Style;
        var search = new FingeringSearch(board, options.Weights(style), order.Length > WideBeamLimit ? 16 : 32, check);
        var total = 0.0;
        var first = 0;
        var end = double.NegativeInfinity;
        for (var i = 0; i < order.Length; i++)
        {
            if (i > first && order[i].Start - end >= SegmentGap) { total += search.Run(order.AsSpan(first, i - first)); first = i; }
            foreach (var n in order[i].Notes) end = Math.Max(end, Math.Max(n.End, order[i].Start));
        }
        return total + search.Run(order.AsSpan(first));
    }

    /// <summary>Bass for a bass neck; Rhythm when most events are chords; Lead for mostly single notes high on the neck; else the default.</summary>
    private static FingeringStyle AutoStyle(Fretboard board, FingerEvent[] events)
    {
        if (board.StringCount == 0) return FingeringStyle.Auto;
        if (board.OpenPitch.Max() <= 50) return FingeringStyle.Bass;
        var chords = events.Count(e => e.Notes.Length > 1);
        if (chords * 2 > events.Length) return FingeringStyle.Rhythm;
        var singles = events.Where(e => e.Notes.Length == 1).Select(e => e.Notes[0].Pitch).Order().ToArray();
        var lead = board.OpenPitch[Math.Min(2, board.StringCount - 1)] + 5;
        return singles.Length * 10 >= events.Length * 7 && singles.Length > 0 && singles[singles.Length / 2] >= lead ? FingeringStyle.Lead : FingeringStyle.Auto;
    }
}

/// <summary>One solve: segment after segment, with arrays that live for one segment.</summary>
internal sealed class FingeringSearch
{
    private const int Lookback = 16;
    private const double ConfidenceScale = 2.0;

    private record struct State(int Shape, int Pos, int Back, double Alpha, double Emit);

    private readonly Fretboard board;
    private readonly FingeringWeights w;
    private readonly int beam;
    private readonly Action? check;
    private readonly FingeringShapes _shapes;
    private readonly List<Shape> _shapeList = new();
    private readonly List<int> _pool = new();
    private readonly List<State> _states = new();
    private readonly List<State> _cand = new();
    private readonly List<(int Event, int Note)> _carried = new();
    private int[] _layerStart = [], _layerCount = [], _shapeStart = [], _carriedStart = [];
    private bool[] _relaxed = [];
    private int[] _cStr = [], _cFret = [], _cPitch = [];
    private readonly int _strings;

    public FingeringSearch(Fretboard board, FingeringWeights w, int beam, Action? check)
    {
        this.board = board; this.w = w; this.beam = beam; this.check = check;
        _shapes = new FingeringShapes(board, w);
        _strings = Math.Max(1, board.StringCount);
    }

    /// <summary>Solves one segment and returns its cost.</summary>
    public double Run(ReadOnlySpan<FingerEvent> seg)
    {
        var n = seg.Length;
        if (board.StringCount == 0) { foreach (var e in seg) Unplace(e); return seg.Length * 2000.0; }
        Reset(n);
        for (var i = 0; i < n; i++)
        {
            if ((i & 255) == 0) check?.Invoke();
            Layer(seg, i);
        }
        var path = new int[n];
        var last = _layerStart[n - 1];
        for (var j = 1; j < _layerCount[n - 1]; j++) if (_states[_layerStart[n - 1] + j].Alpha < _states[last].Alpha) last = _layerStart[n - 1] + j;
        var total = _states[last].Alpha;
        for (int i = n - 1, s = last; i >= 0; i--, s = _states[s].Back) path[i] = s;
        Confidence(seg, path);
        for (var i = 0; i < n; i++) Write(seg[i], _shapeList[_states[path[i]].Shape]);
        return total;
    }

    private void Reset(int n)
    {
        _shapeList.Clear(); _pool.Clear(); _states.Clear(); _carried.Clear();
        _layerStart = new int[n]; _layerCount = new int[n]; _shapeStart = new int[n + 1]; _carriedStart = new int[n + 1]; _relaxed = new bool[n];
        if (_cStr.Length < beam * _strings) { _cStr = new int[beam * _strings]; _cFret = new int[beam * _strings]; _cPitch = new int[beam * _strings]; }
    }

    /// <summary>Builds the states of event <paramref name="i"/>, links each to its best predecessor, and keeps the best <c>beam</c>.</summary>
    private void Layer(ReadOnlySpan<FingerEvent> seg, int i)
    {
        var ev = seg[i];
        CollectCarried(seg, i);
        if (i > 0) PrevCarried(seg, i);
        _shapeStart[i] = _shapeList.Count;
        _shapes.Build(ev.Notes, 0, _shapeList, _pool, _shapeStart[i]);
        var carried = _carriedStart[i + 1] - _carriedStart[i];
        if (carried > 0 && ev.Notes.Length > 1 && i > 0)
            _shapes.Build(ev.Notes, RingingMask(BestOfLayer(i - 1) - _layerStart[i - 1], carried), _shapeList, _pool, _shapeStart[i]);
        _shapeStart[i + 1] = _shapeList.Count;

        var fast = i > 0 && ev.Start - seg[i - 1].Start < FingeringCost.FastGap;
        _cand.Clear();
        for (var sh = _shapeStart[i]; sh < _shapeStart[i + 1]; sh++) AddPositions(seg, i, sh, fast);
        if (i == 0) for (var j = 0; j < _cand.Count; j++) _cand[j] = _cand[j] with { Alpha = _cand[j].Emit };
        else if (!Link(seg, i, relaxed: false)) { Link(seg, i, relaxed: true); _relaxed[i] = true; ev.Flagged = true; }
        _cand.RemoveAll(c => double.IsPositiveInfinity(c.Alpha));   // not reachable under the hard rules
        _cand.Sort((a, b) => a.Alpha.CompareTo(b.Alpha));
        _layerStart[i] = _states.Count;
        _layerCount[i] = Math.Min(beam, _cand.Count);
        for (var k = 0; k < _layerCount[i]; k++) _states.Add(_cand[k]);
    }

    /// <summary>The earlier notes still ringing at event <paramref name="i"/>, newest event first; too many for the strings releases the oldest.</summary>
    private void CollectCarried(ReadOnlySpan<FingerEvent> seg, int i)
    {
        _carriedStart[i] = _carried.Count;
        var room = board.StringCount - seg[i].Notes.Length;
        for (var e = i - 1; e >= Math.Max(0, i - Lookback); e--)
        {
            var notes = seg[e].Notes;
            for (var k = 0; k < notes.Length; k++)
            {
                if (notes[k].End <= seg[i].Start + FingeringCost.RingTolerance || (notes[k].Flags & FingerFlags.Grace) != 0) continue;
                if (_carried.Count - _carriedStart[i] >= room) { seg[i].Flagged = true; continue; }
                _carried.Add((e, k));
            }
        }
        _carriedStart[i + 1] = _carried.Count;
    }

    /// <summary>For every state of layer i-1: the strings, frets and pitches its path gives the notes still ringing at event i.</summary>
    private void PrevCarried(ReadOnlySpan<FingerEvent> seg, int i)
    {
        var from = _carriedStart[i];
        var count = _carriedStart[i + 1] - from;
        if (count == 0) return;
        for (var k = 0; k < _layerCount[i - 1]; k++)
        {
            int idx = _layerStart[i - 1] + k, layer = i - 1;
            for (var c = 0; c < count; c++)
            {
                var (e, note) = _carried[from + c];
                while (layer > e) { idx = _states[idx].Back; layer--; }
                var s = _pool[_shapeList[_states[idx].Shape].Offset + note];
                var at = k * _strings + c;
                _cStr[at] = s;
                _cFret[at] = s < 0 ? 0 : FingeringCost.FretAt(board, seg[e].Notes[note], s);
                _cPitch[at] = seg[e].Notes[note].Pitch;
            }
        }
    }

    private int RingingMask(int k, int count)
    {
        var mask = 0;
        for (var c = 0; c < count; c++) if (_cStr[k * _strings + c] >= 0) mask |= 1 << _cStr[k * _strings + c];
        return mask;
    }

    private int BestOfLayer(int i)
    {
        var best = _layerStart[i];
        for (var k = 1; k < _layerCount[i]; k++) if (_states[_layerStart[i] + k].Alpha < _states[best].Alpha) best = _layerStart[i] + k;
        return best;
    }

    /// <summary>The hand positions a shape is tried at: every first-finger fret whose reach covers its fretted notes; open-string-only
    /// shapes do not fix the hand and copy the positions of the previous event.</summary>
    private void AddPositions(ReadOnlySpan<FingerEvent> seg, int i, int sh, bool fast)
    {
        var shape = _shapeList[sh];
        var n = seg[i].Notes.Length;
        var strings = Strings(shape, n);
        Span<int> frets = n <= 16 ? stackalloc int[n] : new int[n];
        for (var k = 0; k < n; k++) frets[k] = strings[k] < 0 ? 0 : FingeringCost.FretAt(board, seg[i].Notes[k], strings[k]);
        if (shape.FMax > 0)
        {
            // A fallback shape may be wider than any reach: it still gets the position of its lowest fret.
            for (var p = shape.FMin; p >= 1 && (p == shape.FMin || shape.FMax <= p + w.Reach(p)); p--)
                _cand.Add(new State(sh, p, -1, 0, shape.Cost + FingeringCost.Position(w, frets, strings, shape.FMin, shape.FMax, p, fast)));
            return;
        }
        if (i == 0) { _cand.Add(new State(sh, 0, -1, 0, shape.Cost)); return; }
        var first = _cand.Count;
        for (var k = 0; k < _layerCount[i - 1]; k++)
        {
            var p = _states[_layerStart[i - 1] + k].Pos;
            var seen = false;
            for (var c = first; c < _cand.Count && !seen; c++) seen = _cand[c].Pos == p && _cand[c].Shape == sh;
            if (!seen) _cand.Add(new State(sh, p, -1, 0, shape.Cost + FingeringCost.Position(w, frets, strings, 0, 0, p, fast)));
        }
    }

    /// <summary>Gives every candidate of event i its best predecessor; false when none could be reached under the hard rules.</summary>
    private bool Link(ReadOnlySpan<FingerEvent> seg, int i, bool relaxed)
    {
        var any = false;
        for (var j = 0; j < _cand.Count; j++)
        {
            var cand = _cand[j];
            var best = double.PositiveInfinity;
            var back = -1;
            for (var k = 0; k < _layerCount[i - 1]; k++)
            {
                var prev = _layerStart[i - 1] + k;
                if (_states[prev].Alpha >= best) break;   // the layer is sorted by cost and moves cost >= 0: no later one can win
                var t = Transition(seg, i, prev, k, cand, relaxed);
                if (_states[prev].Alpha + t < best) { best = _states[prev].Alpha + t; back = prev; }
            }
            _cand[j] = cand with { Back = back, Alpha = best + cand.Emit };
            any |= back >= 0;
        }
        return any;
    }

    private double Transition(ReadOnlySpan<FingerEvent> seg, int i, int prev, int k, State to, bool relaxed)
    {
        var from = _states[prev];
        var fromShape = _shapeList[from.Shape];
        var count = _carriedStart[i + 1] - _carriedStart[i];
        var at = k * _strings;
        var move = new Move
        {
            PrevNotes = seg[i - 1].Notes, PrevStrings = Strings(fromShape, seg[i - 1].Notes.Length), PrevPos = from.Pos, PrevAllOpen = fromShape.AllOpen,
            Notes = seg[i].Notes, Strings = Strings(_shapeList[to.Shape], seg[i].Notes.Length), Pos = to.Pos,
            CarriedStrings = _cStr.AsSpan(at, count), CarriedFrets = _cFret.AsSpan(at, count), CarriedPitches = _cPitch.AsSpan(at, count),
            Dt = seg[i].Start - seg[i - 1].Start,
        };
        return FingeringCost.Transition(w, board, move, relaxed);
    }

    private ReadOnlySpan<int> Strings(Shape shape, int n) => CollectionsMarshal.AsSpan(_pool).Slice(shape.Offset, n);

    /// <summary>Backward pass: each state's best cost to the end, so alpha + beta is the best whole fingering through it. An event's
    /// confidence is the gap between the chosen state and the best one that puts the notes on other strings.</summary>
    private void Confidence(ReadOnlySpan<FingerEvent> seg, int[] path)
    {
        var n = seg.Length;
        var beta = new double[_states.Count];
        for (var i = n - 1; i >= 1; i--)
        {
            if ((i & 255) == 0) check?.Invoke();
            PrevCarried(seg, i);
            for (var k = 0; k < _layerCount[i - 1]; k++)
            {
                var prev = _layerStart[i - 1] + k;
                var best = double.PositiveInfinity;
                for (var j = 0; j < _layerCount[i]; j++)
                {
                    var to = _layerStart[i] + j;
                    best = Math.Min(best, Transition(seg, i, prev, k, _states[to], _relaxed[i]) + _states[to].Emit + beta[to]);
                }
                beta[prev] = best;
            }
        }
        for (var i = 0; i < n; i++)
        {
            var chosen = _states[path[i]];
            var mine = Strings(_shapeList[chosen.Shape], seg[i].Notes.Length);
            var own = chosen.Alpha + beta[path[i]];
            var other = double.PositiveInfinity;
            for (var j = 0; j < _layerCount[i]; j++)
            {
                var s = _states[_layerStart[i] + j];
                if (!Strings(_shapeList[s.Shape], seg[i].Notes.Length).SequenceEqual(mine)) other = Math.Min(other, s.Alpha + beta[_layerStart[i] + j]);
            }
            seg[i].Confidence = double.IsPositiveInfinity(other) ? 1f : (float)(1 - Math.Exp(-Math.Max(0, other - own) / ConfidenceScale));
        }
    }

    private void Write(FingerEvent ev, Shape shape)
    {
        var strings = Strings(shape, ev.Notes.Length);
        for (var k = 0; k < ev.Notes.Length; k++)
        {
            ref var note = ref ev.Notes[k];
            var s = strings[k];
            note.Fret = s < 0 ? -1 : FingeringCost.FretAt(board, note, s);
            note.String = s;
        }
    }

    private static void Unplace(FingerEvent ev)
    {
        for (var k = 0; k < ev.Notes.Length; k++) { ev.Notes[k].String = -1; ev.Notes[k].Fret = -1; }
        ev.Confidence = 1;
    }
}
