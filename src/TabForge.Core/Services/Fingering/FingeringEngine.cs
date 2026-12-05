using System.Runtime.InteropServices;

namespace TabForge.Services.Fingering;

// Owns: choosing string and fret for pitch-only notes over a whole line (design D section 4): a beam Viterbi over (shape, hand position)
//   states per event, a backward pass for confidence, and the choice between candidate tunings. Pure and deterministic; no statics, nothing
//   kept between calls, and memory bounded per solve (a fixed ring of events, see FingeringSearch).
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
    /// earlier candidate. The events are not changed. <paramref name="prior"/>: an extra cost per event for each candidate.</summary>
    public static int ChooseTuning(IReadOnlyList<Fretboard> candidates, IReadOnlyList<FingerEvent> events, FingeringOptions options,
        Action? check = null, IReadOnlyList<double>? prior = null)
    {
        var best = 0;
        var bestCost = double.PositiveInfinity;
        for (var c = 0; c < candidates.Count; c++)
        {
            check?.Invoke();
            var copy = events.Select(e => new FingerEvent { Start = e.Start, Notes = (FingerNote[])e.Notes.Clone() }).ToArray();
            var cost = SolveCore(candidates[c], copy, options, check) + (prior?[c] ?? 0) * events.Count;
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

/// <summary>One solve: segment after segment. Layers live in a ring of fixed size, so memory does not grow with a segment: when the ring
/// is full, every event more than <see cref="Horizon"/> events behind the newest is decided. That is exact when every surviving state
/// descends from one state there (the usual case); otherwise the best path is kept and the states off it are dropped. Confidence then looks
/// at least <see cref="Horizon"/> events ahead instead of to the segment end. Segments of up to <see cref="Open"/> events are solved exactly.</summary>
internal sealed class FingeringSearch
{
    private const int Lookback = 16;
    private const int Ring = 1024;   // a power of two, so the slot of an event is a mask
    private const int Open = Ring - Lookback - 1;   // the layers a ringing note looks back into stay in the ring
    private const int Horizon = 256;
    private const double ConfidenceScale = 2.0;
    private const double Slack = 0.999;

    /// <summary>A shape at a hand position; <see cref="Step"/> is the move from its best predecessor <see cref="Back"/>.</summary>
    private record struct State(int Shape, int Pos, int Back, double Alpha, double Emit, double Step = 0);

    private readonly Fretboard board;
    private readonly FingeringWeights w;
    private readonly int beam;
    private readonly Action? check;
    private readonly FingeringShapes _shapes;
    private readonly int _strings;
    private readonly List<State> _cand = new();
    private readonly int[] _byCost;
    private readonly double[] _key;
    // Per ring slot (event index modulo Ring): its shapes and their strings, its states (best first), whether a hard rule was relaxed,
    // the earlier notes still ringing (event, note), and per state of the layer before the string, fret and pitch it gives them.
    private List<Shape>[] _shapeList = [];
    private List<int>[] _pool = [];
    private State[] _states = [];
    private double[] _beta = [];
    private int[] _count = [], _path = [], _carEvent = [], _carNote = [], _carCount = [], _cStr = [], _cFret = [], _cPitch = [];
    private bool[] _relaxed = [];
    private MovePart[] _parts = [];
    private int[] _class = [];
    private readonly bool[] _open;
    private readonly double[] _init;
    private readonly double[] _leastShift = new double[2];
    private int _passShapes;
    private readonly int[] _classRep;
    private int[] _partStamp = [];
    private int _stamp;

    public FingeringSearch(Fretboard board, FingeringWeights w, int beam, Action? check)
    {
        this.board = board; this.w = w; this.beam = beam; this.check = check;
        _shapes = new FingeringShapes(board, w);
        _strings = Math.Max(1, board.StringCount);
        _byCost = new int[beam];
        _key = new double[beam];
        _classRep = new int[beam];
        _open = new bool[beam];
        _init = new double[beam];
    }

    private static int Slot(int i) => i & (Ring - 1);

    /// <summary>Solves one segment and returns its cost.</summary>
    public double Run(ReadOnlySpan<FingerEvent> seg)
    {
        var n = seg.Length;
        if (board.StringCount == 0) { foreach (var e in seg) Unplace(e); return seg.Length * 2000.0; }
        Grow(Math.Min(Ring, n));
        var open = 0;
        for (var i = 0; i < n; i++)
        {
            if ((i & 255) == 0) check?.Invoke();
            Layer(seg, i);
            if (i + 1 - open < Open) continue;
            Commit(seg, open, i + 1 - Horizon, i);
            open = i + 1 - Horizon;
        }
        var total = _states[Slot(n - 1) * beam].Alpha;   // layers are sorted: the first state is the cheapest
        Commit(seg, open, n, n - 1);
        return total;
    }

    private void Grow(int slots)
    {
        if (_count.Length >= slots) return;
        Array.Resize(ref _shapeList, slots); Array.Resize(ref _pool, slots);
        for (var s = 0; s < slots; s++) { _shapeList[s] ??= new(); _pool[s] ??= new(); }
        _states = new State[slots * beam]; _beta = new double[slots * beam]; _class = new int[slots * beam];
        _count = new int[slots]; _path = new int[slots]; _carCount = new int[slots]; _relaxed = new bool[slots];
        _carEvent = new int[slots * _strings]; _carNote = new int[slots * _strings];
        _cStr = new int[slots * beam * _strings]; _cFret = new int[slots * beam * _strings]; _cPitch = new int[slots * beam * _strings];
    }

    /// <summary>Builds the states of event <paramref name="i"/>, links each to its best predecessor, and keeps the best <c>beam</c>.</summary>
    private void Layer(ReadOnlySpan<FingerEvent> seg, int i)
    {
        var ev = seg[i];
        var slot = Slot(i);
        CollectCarried(seg, i);
        if (i > 0) PrevCarried(seg, i);
        var shapes = _shapeList[slot];
        shapes.Clear(); _pool[slot].Clear();
        _shapes.Build(ev.Notes, 0, shapes, _pool[slot], 0);
        var carried = _carCount[slot];
        if (carried > 0 && ev.Notes.Length > 1 && i > 0) _shapes.Build(ev.Notes, RingingMask(slot, 0, carried), shapes, _pool[slot], 0);

        var fast = i > 0 && ev.Start - seg[i - 1].Start < FingeringCost.FastGap;
        _cand.Clear();
        for (var sh = 0; sh < shapes.Count; sh++) AddPositions(seg, i, sh, fast);
        _relaxed[slot] = false;
        if (i > 0) Classes(seg, i);
        if (i == 0) for (var j = 0; j < _cand.Count; j++) _cand[j] = _cand[j] with { Alpha = _cand[j].Emit };
        else if (!Link(seg, i, relaxed: false)) { Link(seg, i, relaxed: true); _relaxed[slot] = true; ev.Flagged = true; }
        if (Unreachable()) _cand.RemoveAll(c => double.IsPositiveInfinity(c.Alpha));   // not reachable under the hard rules
        _cand.Sort((a, b) => a.Alpha.CompareTo(b.Alpha));
        _count[slot] = Math.Min(beam, _cand.Count);
        for (var k = 0; k < _count[slot]; k++) _states[slot * beam + k] = _cand[k];
    }

    private bool Unreachable()
    {
        foreach (var c in CollectionsMarshal.AsSpan(_cand)) if (double.IsPositiveInfinity(c.Alpha)) return true;
        return false;
    }

    /// <summary>The earlier notes still ringing at event <paramref name="i"/>, newest event first; too many for the strings releases the oldest.</summary>
    private void CollectCarried(ReadOnlySpan<FingerEvent> seg, int i)
    {
        var at = Slot(i) * _strings;
        var count = 0;
        var room = board.StringCount - seg[i].Notes.Length;
        for (var e = i - 1; e >= Math.Max(0, i - Lookback); e--)
        {
            var notes = seg[e].Notes;
            for (var k = 0; k < notes.Length; k++)
            {
                if (notes[k].End <= seg[i].Start + FingeringCost.RingTolerance || (notes[k].Flags & FingerFlags.Grace) != 0) continue;
                if (count >= room) { seg[i].Flagged = true; continue; }
                _carEvent[at + count] = e; _carNote[at + count] = k;
                count++;
            }
        }
        _carCount[Slot(i)] = count;
    }

    /// <summary>For every state of layer i-1: the strings, frets and pitches its path gives the notes still ringing at event i. Kept per
    /// layer, so the backward pass reads them instead of walking the paths again.</summary>
    private void PrevCarried(ReadOnlySpan<FingerEvent> seg, int i)
    {
        var slot = Slot(i);
        var count = _carCount[slot];
        if (count == 0) return;
        for (var k = 0; k < _count[Slot(i - 1)]; k++)
        {
            int idx = k, layer = i - 1;
            for (var c = 0; c < count; c++)
            {
                int e = _carEvent[slot * _strings + c], note = _carNote[slot * _strings + c];
                while (layer > e) { idx = _states[Slot(layer) * beam + idx].Back; layer--; }
                var from = Slot(layer);
                var s = _pool[from][_shapeList[from][_states[from * beam + idx].Shape].Offset + note];
                var at = (slot * beam + k) * _strings + c;
                _cStr[at] = s;
                _cFret[at] = s < 0 ? 0 : FingeringCost.FretAt(board, seg[e].Notes[note], s);
                _cPitch[at] = seg[e].Notes[note].Pitch;
            }
        }
    }

    /// <summary>Sorts the states of event i-1 into classes whose moves into event i share their position-free part: the same shape, the
    /// same strings for the ringing notes and, when a note of event i glides, the same hand position.</summary>
    private void Classes(ReadOnlySpan<FingerEvent> seg, int i)
    {
        int slot = Slot(i), prev = Slot(i - 1), count = _carCount[slot], classes = 0;
        var byPos = FingeringCost.Glides(seg[i].Notes);
        for (var k = 0; k < _count[prev]; k++)
        {
            var a = _states[prev * beam + k];
            var c = 0;
            for (; c < classes; c++)
            {
                var r = _classRep[c];
                var b = _states[prev * beam + r];
                if (a.Shape == b.Shape && (!byPos || a.Pos == b.Pos)
                    && _cStr.AsSpan((slot * beam + k) * _strings, count).SequenceEqual(_cStr.AsSpan((slot * beam + r) * _strings, count))) break;
            }
            if (c == classes) _classRep[classes++] = k;
            _class[slot * beam + k] = c;
        }
    }

    private int RingingMask(int slot, int k, int count)
    {
        var mask = 0;
        var at = (slot * beam + k) * _strings;
        for (var c = 0; c < count; c++) if (_cStr[at + c] >= 0) mask |= 1 << _cStr[at + c];
        return mask;
    }

    /// <summary>The hand positions a shape is tried at: every first-finger fret whose reach covers its fretted notes; open-string-only
    /// shapes do not fix the hand and copy the positions of the previous event.</summary>
    private void AddPositions(ReadOnlySpan<FingerEvent> seg, int i, int sh, bool fast)
    {
        var slot = Slot(i);
        var shape = _shapeList[slot][sh];
        var n = seg[i].Notes.Length;
        var strings = Strings(slot, shape, n);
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
        var prev = Slot(i - 1);
        for (var k = 0; k < _count[prev]; k++)
        {
            var p = _states[prev * beam + k].Pos;
            var seen = false;
            for (var c = first; c < _cand.Count && !seen; c++) seen = _cand[c].Pos == p && _cand[c].Shape == sh;
            if (!seen) _cand.Add(new State(sh, p, -1, 0, shape.Cost + FingeringCost.Position(w, frets, strings, 0, 0, p, fast)));
        }
    }

    /// <summary>Gives every candidate of event i its best predecessor; false when none could be reached under the hard rules.</summary>
    private bool Link(ReadOnlySpan<FingerEvent> seg, int i, bool relaxed)
    {
        var any = false;
        var (prev, count, bound, speed) = Pass(seg, i);
        var slot = Slot(i);
        foreach (ref var cand in CollectionsMarshal.AsSpan(_cand))
        {
            var best = double.PositiveInfinity;
            var step = 0.0;
            var back = -1;
            var to = cand.Pos;
            for (var k = 0; k < count; k++)
            {
                var alpha = _states[prev + k].Alpha;
                if (alpha >= best) break;   // the layer is sorted by cost and moves cost >= 0: no later one can win
                var pos = _states[prev + k].Pos;
                if (bound && pos != to && pos > 0 && to > 0 && alpha + _leastShift[_open[k] ? 1 : 0] >= best) continue;
                var shift = FingeringCost.Shift(w, pos, _open[k], to, speed);
                if (bound && alpha + shift >= best) continue;   // the hand shift alone already loses
                var t = Transition(seg, i, slot, k, cand.Shape, to, shift, relaxed);
                if (alpha + t < best) { best = alpha + t; back = k; step = t; }
            }
            cand = cand with { Back = back, Alpha = best + cand.Emit, Step = step };
            any |= back >= 0;
        }
        return any;
    }

    /// <summary>Starts a pass over the moves into event <paramref name="i"/>: earlier position-free parts no longer apply. Returns where
    /// the states of event i-1 start and how many there are, whether the shift bounds a move (no note glides), and the speed factor.</summary>
    private (int Prev, int Count, bool Bound, double Speed) Pass(ReadOnlySpan<FingerEvent> seg, int i)
    {
        int prev = Slot(i - 1), count = _count[prev];
        _passShapes = _shapeList[Slot(i)].Count;
        if (_parts.Length < beam * _passShapes) { _parts = new MovePart[beam * _passShapes]; _partStamp = new int[beam * _passShapes]; }
        if (++_stamp == int.MaxValue) { Array.Clear(_partStamp); _stamp = 1; }
        for (var k = 0; k < count; k++) _open[k] = _shapeList[prev][_states[prev * beam + k].Shape].AllOpen;
        var speed = FingeringCost.Speed(seg[i].Start - seg[i - 1].Start);
        // The cheapest shift there is (one fret), less a margin for sums formed in another order: a bound that skips without a doubt.
        _leastShift[0] = FingeringCost.Shift(w, 1, false, 2, speed) * Slack;
        _leastShift[1] = FingeringCost.Shift(w, 1, true, 2, speed) * Slack;
        return (prev * beam, count, !FingeringCost.Glides(seg[i].Notes), speed);
    }

    /// <summary>The move from state <paramref name="k"/> of event i-1 to shape <paramref name="sh"/> at position <paramref name="pos"/> of
    /// event i. Its position-free part is worked out once per class of states and shape in a pass: shapes are tried at several positions.</summary>
    private double Transition(ReadOnlySpan<FingerEvent> seg, int i, int slot, int k, int sh, int pos, double shift, bool relaxed)
    {
        var at = (slot * beam + k) * _strings;
        var key = _class[slot * beam + k] * _passShapes + sh;
        if (_partStamp[key] != _stamp)
        {
            int prev = Slot(i - 1), count = _carCount[slot];
            var from = _states[prev * beam + k];
            var fromShape = _shapeList[prev][from.Shape];
            var move = new Move
            {
                PrevNotes = seg[i - 1].Notes, PrevStrings = Strings(prev, fromShape, seg[i - 1].Notes.Length), PrevPos = from.Pos,
                Notes = seg[i].Notes, Strings = Strings(slot, _shapeList[slot][sh], seg[i].Notes.Length),
                CarriedStrings = _cStr.AsSpan(at, count), CarriedFrets = _cFret.AsSpan(at, count), CarriedPitches = _cPitch.AsSpan(at, count),
                Dt = seg[i].Start - seg[i - 1].Start,
            };
            _parts[key] = FingeringCost.Part(w, board, move, relaxed);
            _partStamp[key] = _stamp;
        }
        return FingeringCost.Finish(w, _parts[key], _cFret.AsSpan(at, _carCount[slot]), pos, shift);
    }

    private ReadOnlySpan<int> Strings(int slot, Shape shape, int n) => CollectionsMarshal.AsSpan(_pool[slot]).Slice(shape.Offset, n);

    /// <summary>Decides events <paramref name="from"/>..<paramref name="to"/>-1 from the cheapest state of event <paramref name="last"/>, the
    /// newest one solved; before the segment end, states of <paramref name="last"/> that do not pass through the decided path are dropped.</summary>
    private void Commit(ReadOnlySpan<FingerEvent> seg, int from, int to, int last)
    {
        for (int i = last, k = 0; i >= from; i--) { _path[Slot(i)] = k; k = _states[Slot(i) * beam + k].Back; }
        if (to <= last)
        {
            var slot = Slot(last) * beam;
            var keep = 0;
            for (var j = 0; j < _count[Slot(last)]; j++)
            {
                var k = j;
                for (var i = last; i >= to; i--) k = _states[Slot(i) * beam + k].Back;
                if (k == _path[Slot(to - 1)]) _states[slot + keep++] = _states[slot + j];
            }
            _count[Slot(last)] = keep;
        }
        Confidence(seg, from, to, last);
        for (var i = from; i < to; i++)
        {
            var slot = Slot(i);
            Write(seg[i], Strings(slot, _shapeList[slot][_states[slot * beam + _path[slot]].Shape], seg[i].Notes.Length));
        }
    }

    /// <summary>Backward pass from <paramref name="last"/>: each state's best cost to there, so alpha + beta is the best fingering through it.
    /// An event's confidence is the gap between the chosen state and the best one that puts the notes on other strings. Moves cost >= 0, so
    /// trying the next layer's states cheapest first stops early without changing the minimum.</summary>
    private void Confidence(ReadOnlySpan<FingerEvent> seg, int from, int to, int last)
    {
        Array.Clear(_beta, Slot(last) * beam, beam);
        for (var i = last; i > from; i--)
        {
            if ((i & 255) == 0) check?.Invoke();
            int slot = Slot(i), prev = Slot(i - 1), n = _count[slot];
            for (var j = 0; j < n; j++) { _byCost[j] = j; _key[j] = _states[slot * beam + j].Emit + _beta[slot * beam + j]; }
            Array.Sort(_key, _byCost, 0, n);
            var (at, count, bound, speed) = Pass(seg, i);
            Array.Fill(_init, double.PositiveInfinity, 0, count);
            for (var j = slot * beam; j < slot * beam + n; j++)   // the move each state came by is known: a tight first bound
                if (_states[j].Back >= 0) _init[_states[j].Back] = Math.Min(_init[_states[j].Back], _states[j].Step + _states[j].Emit + _beta[j]);
            for (var k = 0; k < count; k++)
            {
                var best = _init[k];
                var pos = _states[at + k].Pos;
                var least = _leastShift[_open[k] ? 1 : 0];
                if (double.IsPositiveInfinity(best))   // no state came from this one: start from the cheapest that keeps the hand where it is
                    for (var x = 0; x < n; x++)
                    {
                        var j = slot * beam + _byCost[x];
                        if (_states[j].Pos != pos && _states[j].Pos > 0 && pos > 0) continue;
                        best = Transition(seg, i, slot, k, _states[j].Shape, _states[j].Pos, 0, _relaxed[slot]) + _states[j].Emit + _beta[j];
                        break;
                    }
                for (var x = 0; x < n && _key[x] < best; x++)
                {
                    var j = slot * beam + _byCost[x];
                    var there = _states[j].Pos;
                    if (bound && there != pos && there > 0 && pos > 0 && _key[x] + least >= best) continue;
                    var shift = FingeringCost.Shift(w, pos, _open[k], there, speed);
                    if (bound && shift + _states[j].Emit + _beta[j] >= best) continue;
                    best = Math.Min(best, Transition(seg, i, slot, k, _states[j].Shape, there, shift, _relaxed[slot]) + _states[j].Emit + _beta[j]);
                }
                _beta[prev * beam + k] = best;
            }
        }
        for (var i = from; i < to; i++)
        {
            var slot = Slot(i);
            var chosen = _states[slot * beam + _path[slot]];
            var own = chosen.Alpha + _beta[slot * beam + _path[slot]];
            var other = double.PositiveInfinity;
            for (var j = 0; j < _count[slot]; j++)   // the shapes of an event all differ, so another shape puts the notes on other strings
                if (_states[slot * beam + j].Shape != chosen.Shape) other = Math.Min(other, _states[slot * beam + j].Alpha + _beta[slot * beam + j]);
            seg[i].Confidence = double.IsPositiveInfinity(other) ? 1f : (float)(1 - Math.Exp(-Math.Max(0, other - own) / ConfidenceScale));
        }
    }

    private void Write(FingerEvent ev, ReadOnlySpan<int> strings)
    {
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

