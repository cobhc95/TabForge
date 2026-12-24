namespace TabForge.Services.Import;

/// <summary>One system as the reader network saw it: its answers, where it stands and which staves it has (<see cref="Strings"/> is 0 with no tab).</summary>
internal sealed record SheetSystem(SheetAnswer Answer, int Page, int Number, bool HasNotes, int Strings);

// Owns: turning the reader network's answers, column by column, into bars and beats: where bars and beats stand, frets or pitches (clef, key and
//   accidentals), techniques, voices, and note values that add up to the time signature.
// Does not own: the values' search (SheetValues), the text on the page (SheetHeader) or the song made of it (SheetSongBuilder).
// Tests: SheetReaderTests.
internal sealed class SheetDecoder(int strings)
{
    private const float ClearlyNot = 3;                // a note this sure of no slur is not pulled along by its neighbour
    private const double BeatSeen = .4, BarSeen = .45, SignSeen = .5;
    private const double SureFigure = .7, SureBeat = .5, SureGap = .36, SureLine = .9, PlainValue = .7;       // on test sheets these find half of the wrong bars and doubt 1 of 48 right ones
    private const double NoClef = .5;
    private const double Unfilled = 12;                   // what it costs that a bar's values do not fill it, or its voices stand crosswise
    private const double Bends = 1, FaintRest = 2.5;      // a bar that reads worse than this is tried without the rests seen no surer than that
    private const double CloseCall = 3;                   // between a small note and a full one; past it, tabs without stems lose their grace notes
    private const int DeadFret = 31, PastTheNeck = 29;
    private const int OwnMeterBars = 4;
    private const double OwnMeterShare = .6;
    private static readonly System.Collections.Immutable.ImmutableArray<int> StepPitch = [0, 2, 4, 5, 7, 9, 11];
    // The top line of each clef as it sounds on a guitar or bass (an octave below what is written), as steps from C0: treble (plain, with an 8 below,
    // with an 8 above), bass, drums (no pitch), alto, tenor.
    private static readonly System.Collections.Immutable.ImmutableArray<int> TopLine = [31, 31, 38, 19, 19, 32, 30];
    private const int BassClefAt = 3, DrumClef = 4;

    private readonly List<SheetBar> _bars = new();
    private readonly Dictionary<int, int> _sounded = new();                       // each note height's last pitch, for the ties from it
    /// <summary>How often each open pitch was seen on each string, where notation and tab stand together.</summary>
    public Dictionary<int, Dictionary<int, int>> Open { get; } = new();
    public bool BassClef { get; private set; }
    /// <summary>Whether this is a drum part: by its clef, or by the drum numbers on its tab lines.</summary>
    public bool Drums { get; private set; }

    /// <summary>Columns at least <paramref name="least"/> that are the largest within <paramref name="reach"/>.</summary>
    private static List<int> Peaks(SheetAnswer a, int channel, double least, int reach)
    {
        var found = new List<int>();
        var before = -2;
        for (var c = 0; c < a.Columns; c++)
        {
            var v = a[channel, c];
            if (a.Chance(channel, c) < least) continue;
            var top = true;
            for (var d = Math.Max(0, c - reach); top && d <= Math.Min(a.Columns - 1, c + reach); d++) top = a[channel, d] <= v;
            if (!top) continue;
            if (c - before > 1) found.Add(c);
            before = c;
        }
        return found;
    }

    // The mean of a group's logs over the columns beside the clef and key signature.
    private static double[] Around(SheetAnswer a, int first, int count, int at)
    {
        int from = Math.Max(0, at - 1), to = Math.Min(a.Columns - 1, at + 1);
        var sum = new double[count];
        for (var c = from; c <= to; c++) { var logs = a.Logs(first, count, c); for (var k = 0; k < count; k++) sum[k] += logs[k] / (to - from + 1); }
        return sum;
    }

    private static int Start(SheetAnswer a)
    {
        var first = Enumerable.Range(0, a.Columns).FirstOrDefault(c => Math.Max(a.Chance(SheetAnswer.Beat, c), a.Chance(SheetAnswer.Beat + 1, c)) > BeatSeen, a.Columns - 1);
        var line = Peaks(a, SheetAnswer.Bar, .3, 2);
        return line.Count > 0 && line[0] <= first ? line[0] : Math.Min(2, a.Columns - 1);
    }

    // The clef beside a system's start: how likely there is none, and the logs of each clef, near equal where none is printed.
    private static (double None, double[] Logs) ClefOf(SheetAnswer a, int start)
    {
        var logs = Around(a, SheetAnswer.Clef, TopLine.Length + 1, start);
        var none = Math.Exp(logs[0]);
        return (none, logs.Skip(1).Select(l => Math.Log(Math.Exp(l) + none / TopLine.Length + 1e-4)).ToArray());
    }

    private static int Largest(double[] v) => Array.IndexOf(v, v.Max());

    public int Strings => strings;

    public List<SheetBar> Read(IReadOnlyList<SheetSystem> systems)
    {
        // The clef and key stand at a system's start, but several programs print them only once: the systems vote for one clef, the first one twice.
        var votes = new double[TopLine.Length];
        var first = true;
        foreach (var s in systems.Where(s => s.HasNotes))
        {
            var logs = ClefOf(s.Answer, Start(s.Answer)).Logs;
            for (var k = 0; k < votes.Length; k++) votes[k] += logs[k] * (first ? 2 : 1);
            first = false;
        }
        if (systems.Any(s => s.Strings > 0)) votes[DrumClef] = double.MinValue;        // drums have no tab
        var clef = Largest(votes);
        Drums = systems.Any(s => s.HasNotes) && clef == DrumClef;
        BassClef = systems.Any(s => s.HasNotes) && clef == BassClefAt;
        // A key on the first line and on none after it was printed once, for the whole song.
        var keys = systems.Where(s => s.HasNotes).Select(s => Largest(Around(s.Answer, SheetAnswer.Key, 15, Start(s.Answer))) - 7).ToList();
        var state = new State { SongClef = clef, KeyOnce = keys.Count > 1 && keys[0] != 0 && keys.Skip(1).All(k => k == 0) };
        if (!systems.Any(s => Peaks(s.Answer, SheetAnswer.Bar + 3, SignSeen, 2).Count > 0) && OwnMeter(systems) is var (over, under)) (state.Numerator, state.Denominator) = (over, under);
        foreach (var s in systems) ReadSystem(s, state);
        // A tab whose figures are mostly past any neck is a drum tab: they are drum numbers (36 the kick, 42 the hi-hat).
        var frets = systems.Any(s => s.Strings > 0) ? _bars.SelectMany(b => b.Beats).SelectMany(b => b.Notes).Where(n => (n.Marks & SheetMarks.Dead) == 0).Select(n => n.Fret).ToList() : [];
        Drums |= frets.Count > 0 && 2 * frets.Count(f => f >= PastTheNeck) > frets.Count;
        return _bars;
    }

    // The length a beat of the first voice looks most like, by itself.
    private static double Lightest(SheetAnswer a, int column)
    {
        var cost = Costs(a, 0, column);
        return SheetValues.All[Array.IndexOf(cost, cost.Min())].Ticks;
    }

    // A faint bar line between two short bars that are one whole bar together is no bar line (a stem or a gap in worn lines).
    // Only where the note values are plain to see: a tab in text prints none.
    private static void DropFaintLines(SheetAnswer a, List<int> lines, List<int> beats, double whole)
    {
        double Length(int left, int right) => beats.Where(c => c >= left && c < right && (a.Best(SheetAnswer.Kind, 4, c) & 2) == 0).Sum(c => Lightest(a, c));
        for (var k = lines.Count - 2; k > 0; k--)
        {
            if (a.Chance(SheetAnswer.Bar, lines[k]) >= SureLine || Enumerable.Range(1, 3).Any(sign => a.Chance(SheetAnswer.Bar + sign, lines[k]) > SignSeen)) continue;
            if (beats.Any(c => c >= lines[k - 1] && c < lines[k + 1] && Costs(a, 0, c).Min() > PlainValue)) continue;
            double before = Length(lines[k - 1], lines[k]), after = Length(lines[k], lines[k + 1]);
            if (before > 0 && after > 0 && Math.Abs(before + after - whole) < 1) lines.RemoveAt(k);
        }
    }

    private static IEnumerable<(int Left, int Right)> Between(List<int> lines) => lines.Zip(lines.Skip(1));

    // With no time signature to be seen (or an old one, a lone 3): what most bars add up to by themselves.
    private static (int Over, int Under)? OwnMeter(IReadOnlyList<SheetSystem> systems)
    {
        var sums = new List<int>();
        foreach (var a in systems.Where(s => s.HasNotes).Select(s => s.Answer))
        {
            var beats = Peaks(a, SheetAnswer.Beat, BeatSeen, 1).Where(c => (a.Best(SheetAnswer.Kind, 4, c) & 2) == 0).ToList();
            foreach (var (left, right) in Between(Peaks(a, SheetAnswer.Bar, BarSeen, 2)))
            {
                var values = beats.Where(c => c >= left && c < right).Select(c => Lightest(a, c)).ToList();
                if (values.Count > 1) sums.Add((int)Math.Round(values.Sum()));
            }
        }
        if (sums.Count == 0) return null;
        var most = sums.GroupBy(x => x).MaxBy(g => g.Count())!;
        if (sums.Count < OwnMeterBars && most.Count() < sums.Count) return null;            // of a clipping of a bar or two, all
        var eighths = most.Key / 480;
        if (most.Count() < OwnMeterShare * sums.Count || most.Key % 480 != 0 || eighths is < 2 or > 16) return null;
        return eighths % 2 == 0 ? (eighths / 2, 4) : (eighths, 8);
    }

    private sealed class State
    {
        public int SongClef, Clef, Key, Numerator = 4, Denominator = 4;
        public bool KeyOnce;
    }

    private void ReadSystem(SheetSystem system, State state)
    {
        var a = system.Answer;
        List<int>[] beats = [Peaks(a, SheetAnswer.Beat, BeatSeen, 1), Peaks(a, SheetAnswer.Beat + 1, BeatSeen, 1)];
        var every = beats[0].Concat(beats[1]).Order().ToList();
        var lines = Peaks(a, SheetAnswer.Bar, BarSeen, 2);
        if (every.Count == 0 && lines.Count < 2) return;
        if (lines.Count == 0 || every.Count > 0 && every[0] < lines[0] - 1) lines.Insert(0, 0);
        if (every.Count > 0 && every[^1] > lines[^1]) lines.Add(a.Columns - 1);
        var signs = Peaks(a, SheetAnswer.Bar + 3, SignSeen, 2)
            .Select(c => (At: c, Over: a.Best(SheetAnswer.Over + 1, 16, c) + 1, Under: a.Best(SheetAnswer.Under + 1, 6, c) switch { 0 => 2, 1 => 4, 2 => 8, 3 => 16, 4 => 32, _ => 1 })).ToList();
        foreach (var voice in beats.Append(every)) voice.RemoveAll(c => signs.Any(sign => Math.Abs(sign.At - c) <= 2));      // the 3 and 4 of a time signature are no frets
        state.Clef = state.SongClef;
        if (system.HasNotes)
        {
            var start = Start(a);
            var (none, clef) = ClefOf(a, start);
            if (clef.Max() > -.05 && clef[state.SongClef] < -4 && (system.Strings == 0 || Largest(clef) != DrumClef)) state.Clef = Largest(clef);
            var key = Around(a, SheetAnswer.Key, 15, start);
            // No clef and no key there: the one before goes on.
            if (_bars.Count == 0 || key.Max() > -.35 && (none < NoClef && !state.KeyOnce || Largest(key) != 7)) state.Key = Largest(key) - 7;
        }
        // A clef and time signature with a line behind them are no bar of their own.
        if (lines.Count > 2 && every.Count > 0 && every[0] >= lines[1]
            && lines[1] - lines[0] < .6 * SheetPlane.Median(lines.Skip(1).Zip(lines.Skip(2), (x, y) => (double)(y - x)))) lines.RemoveAt(1);
        // The song's first time signature stands in its first bar: what is before it, if not two beats or more, is the clef and the tempo.
        else if (_bars.Count == 0 && lines.Count > 2 && signs.Count > 0 && signs[0].At >= lines[1] - 1 && signs[0].At < lines[1] + 8
            && every.Count(c => c < lines[1]) < 2 && every.Any(c => c > signs[0].At && c < lines[2]))
        {
            lines.RemoveAt(1);
            foreach (var voice in beats.Append(every)) voice.RemoveAll(c => c < signs[0].At);
        }
        // A time signature opens its bar: with two beats or more before it a bar line was missed, one alone is no beat.
        foreach (var sign in signs)
        {
            var left = lines.LastOrDefault(l => l <= sign.At + 1, -1);
            if (left < 0 || every.Count(c => c >= left && c < sign.At) is not (> 0 and var early)) continue;
            if (early > 1) lines.Insert(lines.IndexOf(left) + 1, sign.At);
            else foreach (var voice in beats.Append(every)) voice.RemoveAll(c => c >= left && c < sign.At);
        }
        if (beats[1].Count == 0 && signs.Count == 0) DropFaintLines(a, lines, beats[0], 3840.0 * state.Numerator / state.Denominator);
        var slurred = Slurred(system, every);
        for (var b = 0; b + 1 < lines.Count; b++)
        {
            int left = lines[b], right = lines[b + 1];
            var columns = every.Where(c => c >= left && c < right).ToList();
            if (columns.Count == 0 && right - left < 7) continue;
            foreach (var sign in signs.Where(s => s.At >= left - 1 && s.At < right)) (state.Numerator, state.Denominator) = (sign.Over, sign.Under);
            var high = system.HasNotes ? Pitches(a, columns, state) : new();
            if (system.HasNotes && system.Strings > 0) SeeOpenStrings(a, system.Strings, columns, high);
            var bar = new List<SheetBeat>();
            var target = 3840.0 * state.Numerator / state.Denominator;
            var unsure = !ReadVoices(system, Enumerable.Range(0, 2).Select(v => Graced(system, v, Found(system, v, beats, left, right, high, slurred), target)).ToArray(), target, bar, _bars.Count == 0);
            bool Sign(int channel, int from, int to) => Enumerable.Range(Math.Max(0, from), Math.Min(a.Columns, to) - Math.Max(0, from)).Any(c => a.Chance(channel, c) > SignSeen);
            _bars.Add(new SheetBar(system.Page, system.Number, state.Numerator, state.Denominator,
                Sign(SheetAnswer.Bar + 1, left - 1, left + 2), Sign(SheetAnswer.Bar + 2, right - 1, right + 2), unsure, Doubtful(system, columns, left, right), bar));
        }
    }

    // Whether a figure, a note head or a beat of the bar was barely one thing rather than another.
    private static bool Doubtful(SheetSystem system, List<int> columns, int left, int right)
    {
        var a = system.Answer;
        double Beat(int c) => Math.Max(a.Chance(SheetAnswer.Beat, c), a.Chance(SheetAnswer.Beat + 1, c));
        if (columns.Any(c => Beat(c) < SureBeat)) return true;
        for (var c = left + 1; c < right - 1; c++) if (Beat(c) > SureGap && !columns.Any(d => Math.Abs(d - c) <= 2)) return true;
        foreach (var c in columns)
        {
            for (var s = 0; s < system.Strings; s++) if (Math.Exp(a.Logs(SheetAnswer.Fret + 32 * s, 32, c).Max()) < SureFigure) return true;
            if (system.Strings > 0) continue;
            for (var k = 0; k < SheetStrips.Steps; k++) if (Math.Abs(a.Chance(SheetAnswer.Step + k, c) - .5) < SureFigure - .5) return true;
        }
        return false;
    }

    // Every note head's pitch, in the order written, so a sharp counts only from where it stands to the end of the bar.
    private Dictionary<(int Step, int Column), int> Pitches(SheetAnswer a, List<int> columns, State state)
    {
        var high = new Dictionary<(int, int), int>();
        var altered = new Dictionary<int, int>();
        foreach (var c in columns.Distinct())
            for (var k = 0; k < SheetStrips.Steps; k++)
            {
                if (a[SheetAnswer.Step + k, c] <= 0) continue;
                var step = TopLine[state.Clef] - (k + SheetStrips.LowestStep);
                var name = ((step % 7) + 7) % 7;
                var sign = a.Best(SheetAnswer.Accidental + 6 * k, 6, c);
                if (sign > 0) altered[step] = sign switch { 1 => -1, 2 => 0, 3 => 1, 4 => 2, _ => -2 };
                ReadOnlySpan<int> sharps = [3, 0, 4, 1, 5, 2, 6], flats = [6, 2, 5, 1, 4, 0, 3];
                var inKey = state.Key > 0 && sharps[..state.Key].Contains(name) ? 1 : state.Key < 0 && flats[..-state.Key].Contains(name) ? -1 : 0;
                var pitch = 12 * ((int)Math.Floor(step / 7.0) + 1) + StepPitch[name] + (altered.TryGetValue(step, out var by) ? by : inKey);
                // A tie over the bar line carries the sign along, for the tied note only.
                if (a[SheetAnswer.StepTie + k, c] > 0 && !altered.ContainsKey(step) && _sounded.TryGetValue(step, out var before) && Math.Abs(before - pitch) <= 2) pitch = before;
                high[(k, c)] = _sounded[step] = pitch;
            }
        return high;
    }

    // Where notation and tab stand together, a note's pitch less its fret is the open string.
    private void SeeOpenStrings(SheetAnswer a, int count, List<int> columns, Dictionary<(int Step, int Column), int> high)
    {
        var usual = SheetHeader.Standard(strings);
        foreach (var c in columns.Where(c => !columns.Contains(c - 1) && !columns.Contains(c + 1)))
        {
            var pitches = high.Where(h => h.Key.Column == c).Select(h => h.Value).Order().ToList();
            var frets = Enumerable.Range(0, count).Select(q => (String: q, Fret: a.Best(SheetAnswer.Fret + 32 * q, 32, c) - 1)).Where(f => f.Fret is >= 0 and < DeadFret - 1).ToList();
            if (pitches.Count == 0 || pitches.Count != frets.Count) continue;
            foreach (var (pitch, f) in pitches.Zip(frets.OrderBy(f => f.String < usual.Length ? usual[f.String] + f.Fret : 0)))
            {
                if (!Open.TryGetValue(f.String, out var seen)) Open[f.String] = seen = new();
                seen[pitch - f.Fret] = seen.GetValueOrDefault(pitch - f.Fret) + 1;
            }
        }
    }

    private static SheetMarks Marks(SheetSystem system, int s, int c, HashSet<(int String, int Column)> slurred)
    {
        var marks = slurred.Contains((s, c)) ? SheetMarks.Hopo : SheetMarks.None;
        for (var k = 1; k < 10; k++) if (system.Answer[SheetAnswer.Technique + 10 * s + k, c] > 0) marks |= (SheetMarks)(1 << k);
        return system.HasNotes ? marks : marks & ~SheetMarks.Accent;             // tabs print no accents: there the network only guesses
    }

    // The notes played by a hammer-on or pull-off, or with one following. Either joins two notes next to each other on a string, so they are
    // judged together: in a chain under one long arc, a note that alone looks doubtful goes with its neighbours.
    private static HashSet<(int String, int Column)> Slurred(SheetSystem system, List<int> every)
    {
        var a = system.Answer;
        var slurred = new HashSet<(int, int)>();
        var sounding = every.Distinct().Where(c => Enumerable.Range(0, 2).Any(v => a.Chance(SheetAnswer.Beat + v, c) > BeatSeen && (a.Best(SheetAnswer.Kind + 4 * v, 4, c) & 1) == 0)).ToList();
        for (var s = 0; s < system.Strings; s++)
        {
            int Fret(int c) => a.Best(SheetAnswer.Fret + 32 * s, 32, c);
            float Own(int c) => a[SheetAnswer.Technique + 10 * s, c];
            foreach (var c in sounding) if (Fret(c) > 0 && Own(c) > 0) slurred.Add((s, c));
            foreach (var (c, d) in Between(sounding))
                if (Fret(c) > 0 && Fret(d) > 0 && Fret(c) != Fret(d) && Own(c) + Own(d) > 0 && Math.Min(Own(c), Own(d)) > -ClearlyNot) { slurred.Add((s, c)); slurred.Add((s, d)); }
        }
        return slurred;
    }

    private readonly record struct Beat(int Column, bool Rest, bool Grace, List<SheetNote> Notes);

    // One voice's beats of a bar, with their notes.
    private static List<Beat> Found(SheetSystem system, int v, List<int>[] beats, int left, int right, Dictionary<(int Step, int Column), int> high, HashSet<(int String, int Column)> slurred)
    {
        var a = system.Answer;
        var found = new List<Beat>();
        foreach (var c in beats[v].Where(c => c >= left && c < right))
        {
            var kind = a.Best(SheetAnswer.Kind + 4 * v, 4, c);
            var (rest, grace) = ((kind & 1) != 0, (kind & 2) != 0);
            var notes = new List<SheetNote>();
            if (!rest)
            {
                var both = beats[1 - v].Any(d => Math.Abs(c - d) <= 1);
                if (system.Strings > 0)
                    for (var s = 0; s < system.Strings; s++)
                    {
                        var fret = a.Best(SheetAnswer.Fret + 32 * s, 32, c);
                        if (fret == 0 || both && a[SheetAnswer.StringVoice + s, c] > 0 != (v == 1)) continue;
                        var marks = Marks(system, s, c, slurred) | (fret == DeadFret ? SheetMarks.Dead : 0) | (a[SheetAnswer.Tie + s, c] > 0 ? SheetMarks.Tied : 0);
                        notes.Add(new SheetNote(s, fret == DeadFret ? 0 : fret - 1, 0, marks));
                    }
                else
                    for (var k = 0; k < SheetStrips.Steps; k++)
                    {
                        if (!high.TryGetValue((k, c), out var midi) || both && a[SheetAnswer.StepVoice + k, c] > 0 != (v == 1)) continue;
                        notes.Add(new SheetNote(0, 0, midi, a[SheetAnswer.StepTie + k, c] > 0 ? SheetMarks.Tied : 0));
                    }
                if (notes.Count == 0) continue;
                BendFretted(notes);
            }
            found.Add(new Beat(c, rest, grace, notes));
        }
        return found;
    }

    // An open string cannot be bent: the arrow beside one in a chord is the nearest fretted note's.
    private static void BendFretted(List<SheetNote> notes)
    {
        for (var i = 0; i < notes.Count; i++)
        {
            if (notes[i] is not { Midi: 0, Fret: 0 } open || (open.Marks & SheetMarks.Bend) == 0) continue;
            var near = Enumerable.Range(0, notes.Count).Where(k => notes[k].Fret > 0).OrderBy(k => Math.Abs(notes[k].String - open.String)).Select(k => (int?)k).FirstOrDefault();
            if (near is not { } to) continue;
            notes[i] = open with { Marks = open.Marks & ~SheetMarks.Bend };
            notes[to] = notes[to] with { Marks = notes[to].Marks | SheetMarks.Bend };
        }
    }

    // A small note takes no time. When it was a close call whether one note is small, and the bar only adds up the other way, it is the other way.
    private static List<Beat> Graced(SheetSystem system, int v, List<Beat> found, double target)
    {
        if (found.Count < 2) return found;
        double Length(Beat b) { var cost = Costs(system.Answer, v, b.Column); return SheetValues.All[Array.IndexOf(cost, cost.Min())].Ticks; }
        var missing = target - found.Where(b => !b.Grace).Sum(Length);
        if (Math.Abs(missing) < 2) return found;
        var (turned, least) = (-1, CloseCall);
        for (var i = 0; i < found.Count; i++)
        {
            if (found[i].Rest || Math.Abs((found[i].Grace ? 1 : -1) * Length(found[i]) - missing) >= 2) continue;
            var kind = system.Answer.Logs(SheetAnswer.Kind + 4 * v, 4, found[i].Column);
            if (Math.Abs(kind[2] - kind[0]) is var by && by < least) (turned, least) = (i, by);
        }
        if (turned >= 0) found[turned] = found[turned] with { Grace = !found[turned].Grace };
        return found;
    }

    // Adds both voices' beats of a bar; false when their values do not fill it. Among two voices a smudge or a fingering can pass
    // for a rest: where the bar reads better without one that was barely seen, by more than the network was sure of it, there is none.
    private static bool ReadVoices(SheetSystem system, List<Beat>[] found, double target, List<SheetBeat> bar, bool opening)
    {
        var (voices, whole, full, bent) = Solve(system, found, target, opening);
        if (!opening && bent > Bends && found.All(f => f.Any(b => !b.Rest && !b.Grace)))
        {
            double Seen((int V, Beat Beat) x) => system.Answer[SheetAnswer.Beat + x.V, x.Beat.Column];
            var all = found;
            var faint = found.SelectMany((f, v) => f.Where(b => b.Rest && !b.Grace).Select(b => (V: v, Beat: b))).Where(x => Seen(x) < FaintRest).OrderBy(Seen).Take(4).ToArray();
            for (var without = 1; without < 1 << faint.Length; without++)
            {
                var gone = faint.Where((_, i) => (without >> i & 1) != 0).ToArray();
                var left = all.Select((f, v) => f.Where(b => !gone.Any(x => x.V == v && x.Beat.Column == b.Column)).ToList()).ToArray();
                if (Enumerable.Range(0, 2).Any(v => all[v].Count > 0 && left[v].All(b => b.Grace))) continue;
                var other = Solve(system, left, target, opening);
                if (other.Bent + gone.Sum(Seen) is var cost && cost < bent) (found, voices, whole, full, bent) = (left, other.Voices, other.Whole, other.Full, cost);
            }
        }
        for (var v = 0; v < 2; v++)
        {
            var i = 0;
            foreach (var beat in found[v])
            {
                var at = i < voices[v].Onsets.Length ? voices[v].Onsets[i] : i > 0 ? voices[v].Onsets[^1] + SheetValues.All[voices[v].Values[^1]].Ticks : 0;
                if (beat.Grace) { bar.Add(new SheetBeat(v, (int)Math.Round(at), 120, 32, 0, (0, 0), beat.Rest, true, beat.Notes)); continue; }
                if (whole[v]) { bar.Add(new SheetBeat(v, 0, (int)Math.Round(target), 1, 0, (0, 0), true, false, beat.Notes)); i++; continue; }
                var value = SheetValues.All[voices[v].Values[i++]];
                bar.Add(new SheetBeat(v, (int)Math.Round(at), (int)Math.Round(value.Ticks), value.Denominator, value.Dots, value.Tuplet, beat.Rest, false, beat.Notes));
            }
        }
        return full;
    }

    // The likeliest values of both voices' beats, and how far they are bent from the likeliest of each beat alone; a hole no rest fills counts too.
    private static (SheetVoices.Voice[] Voices, bool[] Whole, bool Full, double Bent) Solve(SheetSystem system, List<Beat>[] found, double target, bool opening)
    {
        var main = found.Select(f => f.Where(b => !b.Grace).ToList()).ToArray();
        var whole = main.Select(m => m.Count == 1 && m[0].Rest).ToArray();             // a rest alone fills its bar, whatever is drawn
        var voices = new SheetVoices.Voice[2];
        var full = true;
        for (var v = 0; v < 2; v++)
        {
            var columns = main[v].Select(b => b.Column).ToArray();
            var cost = columns.Select(c => Costs(system.Answer, v, c)).ToArray();
            if (!whole[v]) SheetValues.Weigh(cost, target, columns, main[1 - v].Select(b => b.Column).ToArray());
            var (values, fits) = whole[v] || columns.Length == 0 ? (new int[columns.Length], true) : SheetValues.Fill(cost, target, main[v].Select(b => b.Rest).ToArray(), opening && v == 0, columns);
            var at = 0.0;
            // A second voice that enters later starts with the note it stands under.
            if (v == 1 && columns.Length > 0 && voices[0].Columns.Length > 0 && (!fits || columns[0] > voices[0].Columns[0] + 3))
            {
                var near = Enumerable.Range(0, voices[0].Columns.Length).MinBy(i => Math.Abs(voices[0].Columns[i] - columns[0]));
                if (Math.Abs(voices[0].Columns[near] - columns[0]) <= 2) at = voices[0].Onsets[near];
            }
            var onsets = new double[columns.Length];
            for (var i = 0; i < columns.Length; i++) { onsets[i] = at; at += SheetValues.All[values[i]].Ticks; }
            voices[v] = new SheetVoices.Voice(columns, cost, values, onsets);
            full &= fits;
        }
        var both = !whole[0] && !whole[1] && main.All(m => m.Count > 0);
        if (both && (!full || !SheetVoices.Agree(voices[0], voices[1])) && SheetVoices.Together(voices[0], voices[1], target) is var (upper, lower))
            (voices, full) = ([upper, lower], true);
        var bent = (full ? 0 : Unfilled) + (both && !SheetVoices.Agree(voices[0], voices[1]) ? Unfilled : 0);
        for (var v = 0; v < 2; v++) if (!whole[v]) bent += SheetVoices.Bent(voices[v], target);
        return (voices, whole, full, bent);
    }

    private static double[] Costs(SheetAnswer a, int v, int c)
    {
        double[] value = a.Logs(SheetAnswer.Value + 8 * v, 8, c), dots = a.Logs(SheetAnswer.Dots + 3 * v, 3, c), tuplet = a.Logs(SheetAnswer.Tuplet + 7 * v, 7, c);
        return SheetValues.All.Select(d => -(value[d.DenominatorIndex] + dots[d.Dots] + tuplet[d.TupletIndex])).ToArray();
    }
}
