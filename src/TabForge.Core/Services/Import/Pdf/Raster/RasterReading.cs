namespace TabForge.Services.Import;

/// <summary>A note column read from a notation staff picture, in page points: value, dots, tuplet (3 or 0) and head count.</summary>
internal readonly record struct RasterValue(double X, int Denominator, int Dots, int Tuplet, int Heads, bool Up = true, float[]? Odds = null)
{
    /// <summary>The value's length in sixteenths (0 when it was not read).</summary>
    public double Slots => PdfBeat.Length(Denominator, Dots, Tuplet);
}

// Owns: what the picture reader found on one page, in the page points the PDF pipeline works in: each tab staff's frets and unknown
//   symbols, each notation staff's note values, rests and time signatures, the tuning label and string letters; and handing them to the score reader beat by beat.
// Does not own: reading the pictures (RasterPageReader) or the bars and beats (PdfScoreImport).
// Tests: PdfRasterImportTests.
/// <summary>The picture reading of one page, keyed by the <see cref="PdfStaff"/> objects the page's staves list holds.</summary>
internal sealed class RasterReading
{
    private readonly Dictionary<PdfStaff, List<PdfFret>> _frets = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfStaff, List<double>> _unknown = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfStaff, List<RasterValue>> _notes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfStaff, List<(double X, int Denominator, bool? Up, int Tuplet, int Dots)>> _rests = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfStaff, List<(double X, int Numerator, int Denominator)>> _signatures = new(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<PdfStaff, int[]> _tunings = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfStaff, (RasterClef Clef, bool Found)> _clefs = new(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<PdfStaff, List<(double X, bool Start)>> _repeats = new(ReferenceEqualityComparer.Instance);

    public void AddClef(PdfStaff staff, RasterClef clef, bool found) => _clefs[staff] = (clef, found);

    public void AddRepeats(PdfStaff staff, List<(double X, bool Start)> repeats) => _repeats[staff] = repeats;

    /// <summary>The repeat signs on <paramref name="staff"/>: each bar line's x and whether it starts (dots right of it) or ends a repeat.</summary>
    public List<(double X, bool Start)> Repeats(PdfStaff staff) => _repeats.GetValueOrDefault(staff) ?? new();

    /// <summary>The clef read at the start of a notation-only staff (treble, not found, when it was not read).</summary>
    public (RasterClef Clef, bool Found) ClefOf(PdfStaff staff) => _clefs.GetValueOrDefault(staff, (RasterClef.Treble, false));

    /// <summary>The page's tuning label (first page only), or null.</summary>
    public RasterTuningLabel? Tuning { get; set; }

    public void AddStaffTuning(PdfStaff tab, int[] highToLow) => _tunings[tab] = highToLow;

    /// <summary>The open strings (high to low) printed beside <paramref name="tab"/>, or null.</summary>
    public int[]? StaffTuning(PdfStaff tab) => _tunings.GetValueOrDefault(tab);

    private readonly Dictionary<PdfStaff, List<(double From, double To, bool LetRing)>> _spans = new(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<PdfStaff, List<double>> _taps = new(ReferenceEqualityComparer.Instance);

    public void AddSpans(PdfStaff tab, List<(double From, double To, bool LetRing)> spans, List<double> taps)
    {
        _spans[tab] = spans;
        _taps[tab] = taps;
    }

    /// <summary>The x of each tapping mark ("T") over <paramref name="tab"/> in page points.</summary>
    public List<double> Taps(PdfStaff tab) => _taps.GetValueOrDefault(tab) ?? new();

    private readonly Dictionary<PdfStaff, List<double>> _accents = new(ReferenceEqualityComparer.Instance);

    public void AddAccents(PdfStaff staff, List<double> accents) => _accents[staff] = accents;

    /// <summary>The x of each accent read over a notation staff.</summary>
    public List<double> Accents(PdfStaff staff) => _accents.GetValueOrDefault(staff) ?? new();

    /// <summary>The palm-mute and let-ring spans over <paramref name="tab"/> in page points.</summary>
    public List<(double From, double To, bool LetRing)> Spans(PdfStaff tab) => _spans.GetValueOrDefault(tab) ?? new();

    public void AddTab(PdfStaff tab, List<PdfFret> frets, List<double> unknown)
    {
        _frets[tab] = frets;
        _unknown[tab] = unknown;
    }

    public void AddNotation(PdfStaff staff, List<RasterValue> notes, List<(double X, int Denominator, bool? Up, int Tuplet, int Dots)> rests, List<(double, int, int)> signatures)
    {
        _notes[staff] = notes;
        _rests[staff] = rests;
        _signatures[staff] = signatures;
    }

    /// <summary>Whether note values were read for <paramref name="staff"/> (a notation staff, or a tab staff with rhythm drawn over it).</summary>
    public bool HasRhythm(PdfStaff staff) => _notes.GetValueOrDefault(staff) is { Count: > 0 };

    public List<PdfFret> Frets(PdfStaff tab) => _frets.GetValueOrDefault(tab) ?? new List<PdfFret>();

    /// <summary>Whether only tab staves were read and nothing at all was found on them: no fret or unknown symbol (an empty typed or printed tab
    /// staff). A page with notation staves is never blank, since notes the reader missed are not notes that are absent.</summary>
    public bool Blank => _frets.Count > 0 && _notes.Count == 0 && _frets.Values.All(f => f.Count == 0) && _unknown.Values.All(u => u.Count == 0);

    public bool UnknownIn(PdfStaff tab, double x0, double x1) => _unknown.GetValueOrDefault(tab)?.Any(x => x >= x0 && x < x1) == true;

    public List<(double X, int Numerator, int Denominator)> Signatures(PdfStaff staff) => _signatures.GetValueOrDefault(staff) ?? new();

    /// <summary>Gives <paramref name="beat"/> the value of the note column over it (within 0.8 notation spacings); none leaves it unread. A
    /// staff that has stems both ways also gives the beat each voice's value there (the nearest up and down stem).</summary>
    public void Fill(PdfBeat beat, PdfStaff notation)
    {
        if (Near(notation, beat.X) is not { } note) return;
        beat.Denominator = note.Denominator;
        beat.Dots = note.Dots;
        beat.Tuplet = note.Tuplet;
        beat.Odds = note.Odds;
        var all = _notes.GetValueOrDefault(notation) ?? new List<RasterValue>();
        if (!all.Any(n => n.Up) || all.All(n => n.Up)) return;
        var near = all.Where(n => Math.Abs(n.X - beat.X) <= 0.8 * notation.Spacing && n.Denominator > 0).ToList();
        beat.Voiced = near.GroupBy(n => n.Up).Select(g => (g.Key, g.MinBy(n => Math.Abs(n.X - beat.X)).Slots)).ToList();
    }

    private RasterValue? Near(PdfStaff notation, double x)
    {
        RasterValue? best = null;
        foreach (var note in _notes.GetValueOrDefault(notation) ?? new List<RasterValue>())
            if (Math.Abs(note.X - x) <= 0.8 * notation.Spacing && (best is null || Math.Abs(note.X - x) < Math.Abs(best.Value.X - x))) best = note;
        return best;
    }

    public List<PdfBeat> Rests(PdfStaff notation, double x0, double x1) =>
        (_rests.GetValueOrDefault(notation) ?? new()).Where(r => r.X >= x0 && r.X < x1).Select(r => new PdfBeat { X = r.X, Denominator = r.Denominator, Dots = r.Dots, Tuplet = r.Tuplet, RestUp = r.Up }).ToList();

    /// <summary>Note columns with no fret under them: TabForge prints no fret for a tied-to note, so they hold the previous beat's frets (heads
    /// under half a spacing apart, a chord's heads read one by one, are one column).</summary>
    public List<PdfBeat> TiedOver(PdfStaff notation, double x0, double x1, List<PdfBeat> read) =>
        (_notes.GetValueOrDefault(notation) ?? new()).Where(n => n.X >= x0 && n.X < x1 && !read.Any(b => !b.IsRest && Math.Abs(b.X - n.X) <= 0.8 * notation.Spacing))
            .OrderBy(n => n.X).Aggregate(new List<RasterValue>(), (kept, n) => { if (kept.Count == 0 || n.X - kept[^1].X > 0.5 * notation.Spacing) kept.Add(n); return kept; })
            .Select(n => new PdfBeat { X = n.X, Denominator = n.Denominator, Dots = n.Dots, Tuplet = n.Tuplet, Odds = n.Odds, Tied = true, Heads = n.Heads }).ToList();
}
