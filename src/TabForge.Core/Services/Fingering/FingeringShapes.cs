namespace TabForge.Services.Fingering;

// Owns: the candidate shapes of one event: a distinct string per note, inside one reach window, at most four fingers (a barre counts once),
//   searched depth-first from the bass up within a node budget; notes that fit nowhere are dropped inner first, then the top, never the bass.
// Does not own: the costs (FingeringCost) and the hand positions a shape is tried at (FingeringEngine).
// Tests: FingeringShapeTests.

/// <summary>One shape: the string per note sits in the search's string pool at <see cref="Offset"/> (one entry per event note, -1 = not
/// placed). <see cref="FMin"/>..<see cref="FMax"/> are the fretted notes' frets (0 when all open).</summary>
internal readonly record struct Shape(int Offset, double Cost, int FMin, int FMax, bool AllOpen);

/// <summary>Builds the shapes of events one after another; its buffers are reused, so one instance serves one solve on one thread.</summary>
internal sealed class FingeringShapes(Fretboard board, FingeringWeights w)
{
    public const int MaxShapes = 12;
    public const int NodeBudget = 20_000;
    private const double DropInner = 1000, DropOuter = 2000;

    private readonly List<(double Cost, int[] Strings)> _best = new();
    private FingerNote[] _notes = [];
    private int[] _order = [], _current = [], _frets = [], _candString = [], _candFret = [], _candCount = [];
    private double[] _candCost = [];
    private int _budget;

    /// <summary>Appends the best shapes for <paramref name="notes"/> (at least one) to <paramref name="shapes"/>, their strings to
    /// <paramref name="pool"/>. Strings in <paramref name="exclude"/> (a bit mask) are left to the notes still ringing there. Shapes from
    /// index <paramref name="from"/> on belong to the same event and are not added twice.</summary>
    public void Build(FingerNote[] notes, int exclude, List<Shape> shapes, List<int> pool, int from)
    {
        var n = notes.Length;
        var strings = board.StringCount;
        _notes = notes;
        Grow(n, strings);
        for (var i = 0; i < n; i++)   // lowest pitch first, then note order; chords are small, so an insertion sort
        {
            var k = i;
            for (; k > 0 && notes[_order[k - 1]].Pitch > notes[i].Pitch; k--) _order[k] = _order[k - 1];
            _order[k] = i;
        }
        for (var k = 0; k < n; k++) Candidates(k, exclude);
        _best.Clear();
        _budget = NodeBudget;
        Array.Fill(_current, -1, 0, n);
        Search(0, 0, 0, int.MaxValue, 0);
        if (_best.Count == 0) _best.Add((DropOuter * n, Greedy(n)));

        foreach (var (cost, picked) in _best)
        {
            if (Contains(shapes, pool, picked, from)) continue;
            int fMin = int.MaxValue, fMax = 0;
            var anyOpen = false;
            for (var i = 0; i < n; i++)
            {
                if (picked[i] < 0) continue;
                _frets[i] = FingeringCost.FretAt(board, notes[i], picked[i]);
                if (_frets[i] > 0) { fMin = Math.Min(fMin, _frets[i]); fMax = Math.Max(fMax, _frets[i]); } else anyOpen = true;
            }
            shapes.Add(new Shape(pool.Count, cost, fMax > 0 ? fMin : 0, fMax, fMax == 0 && anyOpen));
            pool.AddRange(picked.AsSpan(0, n));
        }
    }

    private void Grow(int n, int strings)
    {
        if (_order.Length < n) { _order = new int[n]; _current = new int[n]; _frets = new int[n]; _candCount = new int[n]; }
        if (_candString.Length < n * strings)
        {
            _candString = new int[n * strings]; _candFret = new int[n * strings]; _candCost = new double[n * strings];
        }
    }

    /// <summary>The strings note <c>_order[k]</c> can sit on, cheapest first.</summary>
    private void Candidates(int k, int exclude)
    {
        var note = _notes[_order[k]];
        var strings = board.StringCount;
        var at = k * strings;
        var count = 0;
        var pinned = (note.Flags & FingerFlags.Pinned) != 0 && note.String >= 0 && note.String < strings;
        for (var s = 0; s < strings; s++)
        {
            if (pinned ? s != note.String : ((exclude >> s) & 1) != 0) continue;
            var f = pinned ? note.Fret : board.FretOf(s, note.Pitch);
            if (f < 0 || (f == 0 && !pinned && (note.Flags & FingerFlags.Bend) != 0)) continue;   // an open string cannot be bent
            var c = pinned ? 0 : FingeringCost.Note(w, board, note, s, f);
            var j = at + count++;
            for (; j > at && _candCost[j - 1] > c; j--)
            {
                _candString[j] = _candString[j - 1]; _candFret[j] = _candFret[j - 1]; _candCost[j] = _candCost[j - 1];
            }
            _candString[j] = s; _candFret[j] = f; _candCost[j] = c;
        }
        _candCount[_order[k]] = count;
    }

    private void Search(int k, double cost, int used, int fMin, int fMax)
    {
        if (--_budget < 0 || (_best.Count == MaxShapes && cost >= _best[^1].Cost)) return;
        var n = _notes.Length;
        if (k == n) { Leaf(cost); return; }
        var note = _order[k];
        var strings = board.StringCount;
        var at = k * strings;
        for (var c = 0; c < _candCount[note]; c++)
        {
            var s = _candString[at + c];
            if (((used >> s) & 1) != 0) continue;
            var f = _candFret[at + c];
            int lo = fMin, hi = fMax;
            if (f > 0) { lo = Math.Min(lo, f); hi = Math.Max(hi, f); if (hi - lo > w.Reach(lo)) continue; }   // reach only shrinks as the window widens
            _current[note] = s;
            Search(k + 1, cost + _candCost[at + c], used | (1 << s), lo, hi);
        }
        _current[note] = -1;
        var bass = k == 0;
        if (bass && _candCount[note] > 0) return;   // the bass is never dropped while it has a string
        Search(k + 1, cost + (bass || k == n - 1 ? DropOuter : DropInner), used, fMin, fMax);
    }

    private void Leaf(double cost)
    {
        var n = _notes.Length;
        if (Fingers(n) > 4) return;
        for (var i = 0; i < n; i++) _frets[i] = _current[i] < 0 ? 0 : FingeringCost.FretAt(board, _notes[i], _current[i]);
        var total = cost + FingeringCost.Shape(w, _notes.AsSpan(0, n), _current.AsSpan(0, n), _frets.AsSpan(0, n), _order.AsSpan(0, n));
        if (_best.Count == MaxShapes && total >= _best[^1].Cost) return;
        var at = _best.Count;
        while (at > 0 && _best[at - 1].Cost > total) at--;
        _best.Insert(at, (total, _current.AsSpan(0, n).ToArray()));
        if (_best.Count > MaxShapes) _best.RemoveAt(MaxShapes);
    }

    /// <summary>Fretting fingers: one per fretted note, but the notes on the lowest fret are one barre when no open string lies between them.</summary>
    private int Fingers(int n)
    {
        int fretted = 0, fMin = int.MaxValue;
        for (var i = 0; i < n; i++)
        {
            if (_current[i] < 0) continue;
            var f = FingeringCost.FretAt(board, _notes[i], _current[i]);
            if (f > 0) { fretted++; fMin = Math.Min(fMin, f); }
        }
        if (fretted <= 4) return fretted;
        int atMin = 0, lo = int.MaxValue, hi = -1;
        for (var i = 0; i < n; i++)
        {
            if (_current[i] < 0 || FingeringCost.FretAt(board, _notes[i], _current[i]) != fMin) continue;
            atMin++; lo = Math.Min(lo, _current[i]); hi = Math.Max(hi, _current[i]);
        }
        for (var i = 0; i < n; i++)
            if (_current[i] > lo && _current[i] < hi && FingeringCost.FretAt(board, _notes[i], _current[i]) == 0) return fretted;
        return fretted - (atMin - 1);
    }

    /// <summary>The last resort when the search found nothing: each note, highest first, on the free string with the lowest fret.</summary>
    private int[] Greedy(int n)
    {
        var picked = new int[n];
        var used = 0;
        for (var k = n - 1; k >= 0; k--)
        {
            var note = _order[k];
            picked[note] = -1;
            var at = k * board.StringCount;
            var bestFret = int.MaxValue;
            for (var c = 0; c < _candCount[note]; c++)
            {
                var s = _candString[at + c];
                if (((used >> s) & 1) == 0 && _candFret[at + c] < bestFret) { bestFret = _candFret[at + c]; picked[note] = s; }
            }
            if (picked[note] >= 0) used |= 1 << picked[note];
        }
        return picked;
    }

    private static bool Contains(List<Shape> shapes, List<int> pool, int[] picked, int from)
    {
        for (var i = from; i < shapes.Count; i++)
        {
            var same = true;
            for (var j = 0; j < picked.Length && same; j++) same = pool[shapes[i].Offset + j] == picked[j];
            if (same) return true;
        }
        return false;
    }
}
