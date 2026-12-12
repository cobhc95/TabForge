namespace TabForge.Services.Import;

/// <summary>One beat of a bar as read: its x, its frets (none for a rest) and its written value (1 whole ... 32; 0 = not read).</summary>
internal sealed class PdfBeat
{
    public double X { get; init; }
    public List<PdfFret> Frets { get; } = new();
    public int Denominator { get; set; }
    /// <summary>Augmentation dots and tuplet (3 for a triplet, else 0): read from page pictures only.</summary>
    public int Dots { get; set; }
    public int Tuplet { get; set; }
    /// <summary>RhythmNet's probability of each value for the note column read over the beat, when there is one.</summary>
    public float[]? Odds { get; set; }
    public bool Accent { get; set; }
    public bool PalmMute { get; set; }
    public bool LetRing { get; set; }
    public bool Tapping { get; set; }
    /// <summary>Held over from the previous beat: note heads in the notation with no fret column under them (Guitar Pro leaves the tab empty).</summary>
    public bool Tied { get; init; }
    /// <summary>A tied-over beat with an unreadable glyph on the tab under it: it copies the frets before it but is played again, not held.</summary>
    public bool Unread { get; set; }
    public int Heads { get; set; }
    public bool IsRest => Frets.Count == 0;
    /// <summary>On a picture's staff with stems both ways: the length in sixteenths of the upper (true) and lower voice's note here; null when
    /// the staff has one voice.</summary>
    public List<(bool Up, double Slots)>? Voiced { get; set; }
    /// <summary>A rest's voice when its height tells it (true: upper, false: lower, null: either).</summary>
    public bool? RestUp { get; init; }

    /// <summary>The length in sixteenths of a written value (0 when not read): one dot adds half, two dots three quarters; a triplet is two thirds.</summary>
    public static double Length(int denominator, int dots, int tuplet = 0) =>
        denominator > 0 ? 16.0 / denominator * (dots >= 2 ? 1.75 : dots == 1 ? 1.5 : 1) * (tuplet == 3 ? 2.0 / 3 : 1) : 0;

    /// <summary>This beat's written length in sixteenths (0 when not read).</summary>
    public double Slots => Length(Denominator, Dots, Tuplet);
}

// Owns: the rhythm of a tab column read from the notation staff paired above it (note-head kind, flags, beams counted on the stem), the
//   rests (glyphs and the whole / half rest blocks) and the time-signature digits.
// Does not own: where staves and bars are (PdfTabLayout) or fitting the values into a bar (PdfScoreImport).
// Tests: PdfImportTests.
/// <summary>Guitar Pro 5 symbol-font codes and the notation-staff geometry of the probe, scaled by the staff's line spacing.</summary>
internal static class PdfRhythm
{
    public const int FilledHead = 'B', HollowHead = 'A', WholeNote = '=', Accent = '>', Sharp = 'D', Flag8 = 'H', Flag16 = 'I';
    public const int QuarterRest = 'P', EighthRest = 'Q', SixteenthRest = 'R', TrebleClef = ':', TabClef = 'c', TempoNote = 'h';

    /// <summary>Codes the reader knows (read or deliberately ignored); anything else in a staff is reported as an unknown symbol.</summary>
    public static bool IsKnown(int code) => code is >= 33 and <= 42 or >= '0' and <= '9' or >= 'n' and <= 'u'
        or FilledHead or HollowHead or WholeNote or Accent or Sharp or Flag8 or Flag16 or QuarterRest or EighthRest or SixteenthRest or TrebleClef or TabClef or TempoNote;

    /// <summary>The written value of the beat whose fret column starts at <paramref name="x"/>: the head kind, then flags or the beams on its stem. 0 = no head found.</summary>
    public static int ValueAt(double x, PdfStaff notation, double tabScale, List<PdfGlyph> music, PdfPage page)
    {
        var s = notation.Spacing;
        var heads = music.Where(g => g.Code is FilledHead or HollowHead or WholeNote && g.X >= x - 2.5 * tabScale && g.X <= x + 0.6 * tabScale).ToList();
        if (heads.Count == 0) return 0;
        if (heads.Any(h => h.Code == WholeNote)) return 1;
        if (heads.Any(h => h.Code == HollowHead)) return 2;
        var headX = heads.Min(h => h.X);
        var flag = music.Where(g => g.Code is Flag8 or Flag16 && g.X >= headX + 0.5 * s && g.X <= headX + 2 * s).Cast<PdfGlyph?>().FirstOrDefault();
        if (flag is { } found) return found.Code == Flag8 ? 8 : 16;
        var low = heads.Min(h => h.Y);
        var high = heads.Max(h => h.Y);
        var stem = page.Lines.Where(l => l.IsVertical && l.X1 >= headX + 0.8 * s && l.X1 <= headX + 1.6 * s && l.MaxY - l.MinY >= 2 * s
                && (Math.Abs(l.MinY - low) <= 1.5 * s || Math.Abs(l.MaxY - high) <= 1.5 * s))
            .OrderByDescending(l => l.MaxY - l.MinY).Cast<PdfLine?>().FirstOrDefault();
        if (stem is not { } stemLine) return 4;
        var up = Math.Abs(stemLine.MinY - low) <= Math.Abs(stemLine.MaxY - high);
        var far = up ? stemLine.MaxY : stemLine.MinY;
        // Beams are black bars about 0.38 line spacings thick crossing the stem near its far end (white slivers between them are not painted).
        var beams = page.Fills.Where(f => !f.Curved && f.MinX <= stemLine.X1 + 0.3 && f.MaxX >= stemLine.X1 - 0.3)
            .Select(f => f.YAt(stemLine.X1))
            .Where(y => y.High - y.Low >= 0.15 * s && y.High - y.Low <= 0.6 * s
                && (up ? y.High <= far + 0.3 * s && y.Low >= far - 2.8 * s : y.Low >= far - 0.3 * s && y.High <= far + 2.8 * s))
            .Select(y => Math.Round(y.Low, 1)).Distinct().Count();
        return beams == 0 ? 4 : 4 << Math.Min(beams, 3);
    }

    /// <summary>The tied-over beats of a bar range: full-size note heads more than 1.5 line spacings right of every fret column's heads. Heads
    /// closer together than that are one chord (a second's head sits on the other side of the stem). Their frets come from the previous beat.</summary>
    public static List<PdfBeat> TiedOver(PdfStaff notation, double tabScale, double x0, double x1, List<PdfGlyph> music, PdfPage page, List<PdfBeat> read)
    {
        var s = notation.Spacing;
        var minSize = 0.8 * 23 * s / PdfTabLayout.ProbeNotationSpacing;
        var tied = new List<PdfBeat>();
        foreach (var head in music.Where(g => g.Code is FilledHead or HollowHead or WholeNote && g.Size >= minSize && g.X + 0.75 * tabScale >= x0
            && g.X + 0.75 * tabScale < x1 && !read.Any(b => !b.IsRest && g.X >= b.X - 2.5 * tabScale && g.X <= b.X + 1.5 * s)).OrderBy(g => g.X))
        {
            if (tied.Count > 0 && head.X - tied[^1].X + 0.75 * tabScale <= 1.5 * s) { tied[^1].Heads++; continue; }
            var x = head.X + 0.75 * tabScale;
            tied.Add(new PdfBeat { X = x, Denominator = ValueAt(x, notation, tabScale, music, page), Tied = true, Heads = 1 });
        }
        return tied;
    }

    /// <summary>The rests of a bar range: quarter / eighth / sixteenth rest glyphs, and the black blocks of a whole rest (hanging from the
    /// second line) and a half rest (sitting on the middle line).</summary>
    public static List<PdfBeat> Rests(PdfStaff notation, double fromX, double toX, List<PdfGlyph> music, PdfPage page)
    {
        var s = notation.Spacing;
        var rests = new List<PdfBeat>();
        foreach (var g in music)
        {
            if (g.X < fromX || g.X >= toX || g.Y < notation.Bottom - 2 * s || g.Y > notation.Top + 2 * s) continue;
            var value = g.Code switch { QuarterRest => 4, EighthRest => 8, SixteenthRest => 16, _ => 0 };
            if (value > 0) rests.Add(new PdfBeat { X = g.X, Denominator = value });
        }
        foreach (var f in page.Fills)
        {
            double w = f.MaxX - f.MinX, h = f.MaxY - f.MinY;
            if (f.Curved || f.MinX < fromX || f.MinX >= toX || w < 0.9 * s || w > 1.5 * s || h < 0.35 * s || h > 0.7 * s) continue;
            if (Math.Abs(f.MaxY - notation.Ys[1]) < 0.25 * s) rests.Add(new PdfBeat { X = f.MinX, Denominator = 1 });
            else if (Math.Abs(f.MinY - notation.Ys[2]) < 0.25 * s) rests.Add(new PdfBeat { X = f.MinX, Denominator = 2 });
        }
        return rests;
    }

    /// <summary>Time signatures on a staff as (x, numerator, denominator): symbol-font digits of at least three line spacings, the
    /// numerator above the middle line, the denominator below.</summary>
    public static List<(double X, int Numerator, int Denominator)> TimeSignatures(PdfStaff staff, List<PdfGlyph> music)
    {
        var s = staff.Spacing;
        var middle = (staff.Top + staff.Bottom) / 2;
        var digits = music.Where(g => g.Code is >= '0' and <= '9' && g.Size >= 3 * s && g.X >= staff.Left && g.X <= staff.Right
            && g.Y >= staff.Bottom - s && g.Y <= staff.Top + s).OrderBy(g => g.X).ToList();
        var found = new List<(double, int, int)>();
        var i = 0;
        while (i < digits.Count)
        {
            var group = digits.Skip(i).TakeWhile(g => g.X - digits[i].X < 1.5 * s).ToList();
            i += group.Count;
            var top = Number(group.Where(g => g.Y > middle));
            var bottom = Number(group.Where(g => g.Y <= middle));
            if (top is >= 1 and <= 32 && bottom is 1 or 2 or 4 or 8 or 16 or 32 or 64) found.Add((group[0].X, top, bottom));
        }
        return found;
    }

    private static int Number(IEnumerable<PdfGlyph> digits)
    {
        var value = 0;
        foreach (var d in digits.OrderBy(d => d.X).Take(3)) value = value * 10 + d.Code - '0';
        return value;
    }
}
