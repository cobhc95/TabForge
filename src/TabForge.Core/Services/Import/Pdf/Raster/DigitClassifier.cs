namespace TabForge.Services.Import;

/// <summary>A glyph reduced to what the digit classifier compares: a 12 x 16 ink grid scaled by height (the width keeps the aspect),
/// its zero-mean unit-length vector, the aspect ratio and the number of enclosed holes.</summary>
internal sealed class DigitFeatures
{
    public const int GridColumns = 12, GridRows = 16, Size = GridColumns * GridRows;

    private DigitFeatures(float[] grid, float aspect, int holes, float top = float.NaN, float bottom = float.NaN)
    {
        Grid = grid;
        Aspect = aspect;
        Holes = holes;
        Top = top;
        Bottom = bottom;
        var mean = grid.Average();
        Vector = grid.Select(v => v - mean).ToArray();
        var norm = MathF.Sqrt(Vector.Sum(v => v * v));
        if (norm > 0) for (var i = 0; i < Vector.Length; i++) Vector[i] /= norm;
    }

    public float[] Grid { get; }
    public float[] Vector { get; }
    public float Aspect { get; }
    public int Holes { get; }
    /// <summary>For text: the glyph's top below the line's cap height and its bottom below the baseline, in cap heights (NaN for digits on tab).</summary>
    public float Top { get; }
    public float Bottom { get; }
    public bool HasPosition => !float.IsNaN(Top);

    public static DigitFeatures FromGrid(float[] grid, float aspect, int holes, float top = float.NaN, float bottom = float.NaN) => new(grid, aspect, holes, top, bottom);

    /// <summary>The glyph's size in the picture as it came (before any enlarging), for a glyph so small that the classifier compares it with templates
    /// shrunk to the same size; 0 when not given.</summary>
    public int SourceWidth { get; private init; }
    public int SourceHeight { get; private init; }

    /// <summary>The same glyph, marked as <paramref name="width"/> x <paramref name="height"/> pixels in the picture as it came.</summary>
    public DigitFeatures FromSource(int width, int height) => new(Grid, Aspect, Holes, Top, Bottom) { SourceWidth = width, SourceHeight = height };

    /// <summary>The same glyph placed on its text line (see <see cref="Top"/>).</summary>
    public DigitFeatures At(float top, float bottom) => new(Grid, Aspect, Holes, top, bottom);

    /// <summary>Features of a tight cut of ink values (0 paper .. 1 ink), <paramref name="w"/> x <paramref name="h"/>; <paramref name="scale"/>: how many times
    /// the picture was enlarged (a hole must be at least two of its own pixels).</summary>
    public static DigitFeatures From(float[] ink, int w, int h, int scale = 1)
    {
        var nw = Math.Clamp((int)Math.Round(w * (double)GridRows / h), 1, GridColumns);
        var scaled = Resample(Resample(ink, w, h, nw, true), nw, h, GridRows, false);
        var grid = new float[Size];
        var x0 = (GridColumns - nw) / 2;
        for (var y = 0; y < GridRows; y++)
            for (var x = 0; x < nw; x++) grid[y * GridColumns + x0 + x] = scaled[y * nw + x];
        return new DigitFeatures(grid, w / (float)h, CountHoles(ink, w, h, 2 * scale * scale, scale > 1 ? SmallGapInk : 0.5f));
    }

    /// <summary>Area-average resampling along one axis (<paramref name="across"/>: x) to <paramref name="n"/> cells.</summary>
    internal static float[] Resample(float[] src, int w, int h, int n, bool across)
    {
        int length = across ? w : h, other = across ? h : w;
        var output = new float[across ? n * h : w * n];
        var step = length / (double)n;
        for (var o = 0; o < other; o++)
            for (var c = 0; c < n; c++)
            {
                double from = c * step, to = (c + 1) * step, sum = 0;
                for (var i = (int)from; i < Math.Min(length, (int)Math.Ceiling(to)); i++)
                {
                    var cover = Math.Min(to, i + 1) - Math.Max(from, i);
                    if (cover > 0) sum += cover * src[across ? o * w + i : i * w + o];
                }
                output[across ? o * n + c : c * w + o] = (float)(sum / step);
            }
        return output;
    }

    /// <summary>In an enlarged picture a glyph's narrow gaps (the open side of a 3) hold grey; below this much ink they still count as paper.</summary>
    private const float SmallGapInk = 0.8f;

    /// <summary>Background areas (ink below <paramref name="paper"/>) enclosed by ink and not touching the cut's edge, at least 1/150 of its area.</summary>
    private static int CountHoles(float[] ink, int w, int h, int least, float paper)
    {
        int pw = w + 2, ph = h + 2;
        var seen = new bool[pw * ph];
        bool Background(int x, int y) => x == 0 || y == 0 || x == pw - 1 || y == ph - 1 || ink[(y - 1) * w + x - 1] < paper;
        int Flood(int start)
        {
            var stack = new Stack<int>();
            stack.Push(start);
            seen[start] = true;
            var count = 0;
            while (stack.Count > 0)
            {
                var at = stack.Pop();
                count++;
                int x = at % pw, y = at / pw;
                foreach (var (nx, ny) in new[] { (x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1) })
                {
                    if (nx < 0 || ny < 0 || nx >= pw || ny >= ph || seen[ny * pw + nx] || !Background(nx, ny)) continue;
                    seen[ny * pw + nx] = true;
                    stack.Push(ny * pw + nx);
                }
            }
            return count;
        }
        Flood(0);
        var holes = 0;
        for (var i = 0; i < seen.Length; i++)
            if (!seen[i] && Background(i % pw, i / pw) && Flood(i) >= Math.Max(least, w * h / 150)) holes++;
        return holes;
    }
}

// Owns: telling fret glyphs apart: 0-9, X (dead note) and the brackets of a ghost note, by the nearest template per class (cosine of the
//   centred grids, minus aspect and hole-count penalties), with the margin to the next class as the confidence; the templates are open-font
//   renders (RasterDigits.bin, written by PdfRasterTemplateTests) and the document's own confident glyphs learned during one import; the
//   same for label text (RasterLetters.bin: letters, digits, signs), where the glyph's place on its line also counts; for fret glyphs, the
//   trained network (DigitNet) read first with the templates as its check.
// Does not own: finding the glyphs (RasterGlyphs) or what an unsure glyph means for the song (RasterPageReader).
// Tests: PdfRasterImportTests, PdfRasterTemplateTests.
/// <summary>The digit classifier of one import; it holds no state between imports.</summary>
internal sealed class DigitClassifier
{
    public const string Classes = "0123456789X()";
    public const string ResourceName = "TabForge.RasterDigits.bin";
    /// <summary>The text classes (tuning labels): letters, digits and the few signs they use.</summary>
    public const string TextClasses = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789#=().-";
    public const string TextResourceName = "TabForge.RasterLetters.bin";
    /// <summary>A glyph read with a margin below this, or a score below <see cref="SureScore"/>, is kept as the best guess and flagged.</summary>
    public const float SureMargin = 0.06f, SureScore = 0.55f;
    private const int LearnedPerClass = 20;
    /// <summary>Glyphs shorter than this in the picture as it came are compared with templates shrunk to their size: a 7-pixel 3 and 8 differ only in
    /// a few grey pixels, which the full-size templates do not show.</summary>
    public const int SmallGlyph = 12;
    private const float SmallSureMargin = 0.2f;
    private const float HolePenalty = 0.25f;

    private readonly Dictionary<(int W, int H, int Columns), float[][]> _shrunk = new();
    private int[]? _usualHoles;

    private readonly List<(char Class, DigitFeatures Features)> _templates = new();
    private readonly string _classes;

    private DigitClassifier(string classes) => _classes = classes;

    public int TemplateCount => _templates.Count;

    /// <summary>The open-font templates embedded in the Core (none when the resource is missing: every glyph is then unsure until learned).</summary>
    public static DigitClassifier Load()
    {
        var classifier = Load(ResourceName, Classes);
        classifier._net = DigitNet.Load();
        classifier._markNet = DigitNet.LoadMarks();
        return classifier;
    }

    /// <summary>The trained network read with the templates (null: the templates read alone).</summary>
    private DigitNet? _net, _markNet;

    /// <summary>This classifier with another trained network, or none (null: the templates alone), for comparing the two.</summary>
    public DigitClassifier With(DigitNet? net)
    {
        _net = net;
        return this;
    }

    /// <summary>The network's least probability for a reading it is sure of alone, and the one above which it overrules an unsure template reading.</summary>
    private const float NetSure = 0.9f, NetTaken = 0.6f;

    /// <summary>The trained network first, the templates as a check: the network's class when it is fairly sure (and it is a fret glyph), else the
    /// templates'; sure only when both name the same class and either is sure. A glyph the network calls no fret glyph, or one the two disagree
    /// on, is kept as the best guess and flagged. A class whose templates never have the glyph's hole count is not sure either.</summary>
    public (char Class, float Score, float Margin) Classify(DigitFeatures f) => Classify(f, _net);

    /// <summary>A digit of notation (a time signature's, a tuplet's, a tempo's), read with the network for those (the fret network was trained on
    /// tab staves only).</summary>
    public (char Class, float Score, float Margin) ClassifyMark(DigitFeatures f) => Classify(f, _markNet);

    private (char Class, float Score, float Margin) Classify(DigitFeatures f, DigitNet? net)
    {
        var read = ClassifyByTemplates(f);
        if (net is null) return read;
        var p = net.Probabilities(f);
        int top = 0, second = -1;
        for (var k = 1; k < p.Length; k++)
        {
            if (p[k] > p[top]) { second = top; top = k; }
            else if (second < 0 || p[k] > p[second]) second = k;
        }
        var netClass = DigitNet.Classes[top];
        var unsure = Math.Min(read.Margin, SureMargin / 2);
        if (netClass == DigitNet.Reject) return p[top] >= NetTaken ? (read.Class, read.Score, unsure) : read;
        var holesFit = HolesFit(netClass, f.Holes);
        if (netClass == read.Class)
        {
            var sure = holesFit && (IsSure(read) || p[top] >= NetSure);
            return sure ? (read.Class, Math.Max(read.Score, Math.Min(p[top], 1f)), Math.Max(read.Margin, 2 * SureMargin * (p[top] - p[second]))) : (read.Class, read.Score, unsure);
        }
        return p[top] >= NetTaken && holesFit ? (netClass, p[top], unsure) : (read.Class, read.Score, unsure);
    }

    /// <summary>Whether any template of <paramref name="cls"/> has <paramref name="holes"/> holes (no templates: anything fits).</summary>
    private bool HolesFit(char cls, int holes)
    {
        var any = false;
        foreach (var (c, t) in _templates)
        {
            if (c != cls) continue;
            any = true;
            if (Math.Min(t.Holes, 3) == Math.Min(holes, 3)) return true;
        }
        return !any;
    }

    /// <summary>The open-font text templates (letters, digits, signs) for reading labels such as the tuning.</summary>
    public static DigitClassifier LoadText() => Load(TextResourceName, TextClasses);

    private static DigitClassifier Load(string resource, string classes)
    {
        var classifier = new DigitClassifier(classes);
        using var stream = typeof(DigitClassifier).Assembly.GetManifestResourceStream(resource);
        if (stream is not null) classifier.Read(stream);
        return classifier;
    }

    private void Read(Stream stream)
    {
        using var reader = new BinaryReader(stream);
        if (reader.ReadUInt32() != Magic) return;
        var version = reader.ReadByte();
        if (version is not (1 or 2 or 3)) return;
        var count = reader.ReadUInt16();
        for (var i = 0; i < count; i++)
        {
            var cls = (char)reader.ReadByte();
            var aspect = reader.ReadUInt16() / 1000f;
            var holes = reader.ReadByte();
            float top = float.NaN, bottom = float.NaN;
            if (version >= 2) { top = reader.ReadInt16() / 1000f; bottom = reader.ReadInt16() / 1000f; }
            var grid = version == 3
                ? reader.ReadBytes(DigitFeatures.Size / 2).SelectMany(b => new[] { (b >> 4) / 15f, (b & 15) / 15f }).ToArray()
                : reader.ReadBytes(DigitFeatures.Size).Select(b => b / 255f).ToArray();
            if (grid.Length == DigitFeatures.Size && _classes.Contains(cls)) _templates.Add((cls, DigitFeatures.FromGrid(grid, aspect, holes, top, bottom)));
        }
    }

    private const uint Magic = 0x44524654;   // "TFRD"

    /// <summary>Writes templates in the resource format (the generator test uses it): version 1 keeps 8-bit grids; version 3 (every template
    /// placed) also keeps each glyph's place on its line and packs the grid into 4-bit steps, two cells a byte (version 2: placed, 8-bit).</summary>
    public static void Write(Stream stream, IReadOnlyList<(char Class, DigitFeatures Features)> templates)
    {
        using var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        var placed = templates.Count > 0 && templates.All(t => t.Features.HasPosition);
        writer.Write(Magic);
        writer.Write((byte)(placed ? 3 : 1));
        writer.Write((ushort)templates.Count);
        foreach (var (cls, f) in templates)
        {
            writer.Write((byte)cls);
            writer.Write((ushort)Math.Clamp(f.Aspect * 1000, 0, ushort.MaxValue));
            writer.Write((byte)Math.Min(f.Holes, 255));
            if (placed) { writer.Write((short)Math.Clamp(f.Top * 1000, short.MinValue, short.MaxValue)); writer.Write((short)Math.Clamp(f.Bottom * 1000, short.MinValue, short.MaxValue)); }
            if (!placed) { writer.Write(f.Grid.Select(v => (byte)Math.Clamp(Math.Round(v * 255), 0, 255)).ToArray()); continue; }
            var steps = f.Grid.Select(v => (int)Math.Clamp(Math.Round(v * 15), 0, 15)).ToArray();
            for (var i = 0; i + 1 < steps.Length; i += 2) writer.Write((byte)(steps[i] << 4 | steps[i + 1]));
        }
    }

    /// <summary>The best class by the templates, its score and the margin to the best other class.</summary>
    public (char Class, float Score, float Margin) ClassifyByTemplates(DigitFeatures f)
    {
        Span<float> best = stackalloc float[_classes.Length];
        best.Fill(float.MinValue);
        Span<int> holeMask = stackalloc int[_classes.Length];
        holeMask.Clear();
        foreach (var (cls, t) in _templates) holeMask[_classes.IndexOf(cls)] |= 1 << Math.Min(t.Holes, 3);
        var small = f.SourceHeight is > 0 and < SmallGlyph;
        var shrunk = small ? Shrunk(f) : null;
        var usual = small ? UsualHoles() : null;
        var own = small ? Unit(Columns(f.Grid, Columns(f.Aspect))) : f.Vector;
        for (var k = 0; k < _templates.Count; k++)
        {
            var (cls, t) = _templates[k];
            if (small && t.SourceHeight > 0) continue;   // learned small glyphs carry their own blur twice over: measured, they only add misreads
            var c = _classes.IndexOf(cls);
            var vector = shrunk?[k] ?? t.Vector;
            var dot = 0f;
            for (var i = 0; i < own.Length; i++) dot += own[i] * vector[i];
            var score = dot - 0.5f * MathF.Abs(MathF.Log(Math.Max(0.05f, f.Aspect) / Math.Max(0.05f, t.Aspect)));
            if ((holeMask[c] & (1 << Math.Min(f.Holes, 3))) == 0) score -= HolePenalty;
            // A small glyph's holes survive at its own size (an 8 keeps at least one, a 3 has none), so a count two away from the class's usual one is vetoed too.
            else if (usual is not null && Math.Abs(f.Holes - usual[c]) >= 2) score -= HolePenalty;
            if (f.HasPosition && t.HasPosition) score -= MathF.Abs(f.Top - t.Top) + MathF.Abs(f.Bottom - t.Bottom);   // o and O, p and P
            if (score > best[c]) best[c] = score;
        }
        int first = 0, second = -1;
        for (var c = 1; c < best.Length; c++)
        {
            if (best[c] > best[first]) { second = first; first = c; }
            else if (second < 0 || best[c] > best[second]) second = c;
        }
        if (best[first] == float.MinValue) return ('?', 0, 0);
        var margin = second < 0 || best[second] == float.MinValue ? 1 : best[first] - best[second];
        // A small glyph's margin counts for less: at 4 by 7 pixels a 3 and an 8 differ by a pixel or two, so it is sure only well clear of the next class.
        return (_classes[first], best[first], small ? margin * SureMargin / SmallSureMargin : margin);
    }

    public static bool IsSure((char Class, float Score, float Margin) read) => read.Margin >= SureMargin && read.Score >= SureScore;

    /// <summary>Every template shrunk to the glyph's size in the picture as it came and grown back to the glyph's own columns of the grid, so both lose
    /// the same detail; compared over those columns only (the empty columns either side say nothing about a narrow glyph). Cached per size for this import.</summary>
    private float[][] Shrunk(DigitFeatures f)
    {
        int w = Math.Max(1, f.SourceWidth), h = Math.Max(1, f.SourceHeight);
        var columns = Columns(f.Aspect);
        if (_shrunk.TryGetValue((w, h, columns), out var cached) && cached.Length == _templates.Count) return cached;
        var all = new float[_templates.Count][];
        for (var k = 0; k < all.Length; k++)
        {
            var t = _templates[k].Features;
            var tw = Columns(t.Aspect);
            var own = Columns(t.Grid, tw);
            var tiny = DigitFeatures.Resample(DigitFeatures.Resample(own, tw, DigitFeatures.GridRows, w, true), w, DigitFeatures.GridRows, h, false);
            all[k] = Unit(DigitFeatures.Resample(DigitFeatures.Resample(tiny, w, h, columns, true), columns, h, DigitFeatures.GridRows, false));
        }
        return _shrunk[(w, h, columns)] = all;
    }

    /// <summary>How many grid columns a glyph of this aspect fills (centred).</summary>
    private static int Columns(float aspect) => Math.Clamp((int)Math.Round(aspect * DigitFeatures.GridRows), 1, DigitFeatures.GridColumns);

    /// <summary>The <paramref name="columns"/> centred columns of a grid, row by row.</summary>
    private static float[] Columns(float[] grid, int columns)
    {
        var x0 = (DigitFeatures.GridColumns - columns) / 2;
        var cut = new float[columns * DigitFeatures.GridRows];
        for (var y = 0; y < DigitFeatures.GridRows; y++) Array.Copy(grid, y * DigitFeatures.GridColumns + x0, cut, y * columns, columns);
        return cut;
    }

    /// <summary>Zero mean, unit length (all zero stays zero).</summary>
    private static float[] Unit(float[] values)
    {
        var mean = values.Average();
        var v = values.Select(x => x - mean).ToArray();
        var norm = MathF.Sqrt(v.Sum(x => x * x));
        if (norm > 0) for (var i = 0; i < v.Length; i++) v[i] /= norm;
        return v;
    }

    /// <summary>The usual (median) hole count of each class's templates.</summary>
    private int[] UsualHoles() => _usualHoles ??= _classes.Select(c =>
    {
        var holes = _templates.Where(t => t.Class == c).Select(t => t.Features.Holes).Order().ToList();
        return holes.Count == 0 ? 0 : holes[holes.Count / 2];
    }).ToArray();

    /// <summary>Adds up to 20 of the document's own clearly read glyphs per class as templates for this import only: the best-read one, then
    /// each time the one least like those already taken, so the document's variants (sub-pixel positions, sizes) are all covered.</summary>
    public void Learn(IEnumerable<(DigitFeatures Features, (char Class, float Score, float Margin) Read)> glyphs)
    {
        foreach (var group in glyphs.Where(g => g.Read.Margin >= 2 * SureMargin && g.Read.Score >= 0.7f && _classes.Contains(g.Read.Class)).GroupBy(g => g.Read.Class))
        {
            var pool = group.Select(g => g.Features).Take(2_000).ToList();
            var taken = new List<DigitFeatures> { group.MaxBy(g => g.Read.Score).Features };
            var nearest = pool.Select(f => Dot(f, taken[0])).ToArray();
            while (taken.Count < LearnedPerClass)
            {
                var far = Array.IndexOf(nearest, nearest.Min());
                if (nearest[far] > 0.98f) break;   // the rest are copies of what is taken
                taken.Add(pool[far]);
                for (var i = 0; i < pool.Count; i++) nearest[i] = Math.Max(nearest[i], Dot(pool[i], pool[far]));
            }
            foreach (var features in taken) _templates.Add((group.Key, features));
        }
        _usualHoles = null;
    }

    private static float Dot(DigitFeatures a, DigitFeatures b)
    {
        var dot = 0f;
        for (var i = 0; i < DigitFeatures.Size; i++) dot += a.Vector[i] * b.Vector[i];
        return dot;
    }
}
