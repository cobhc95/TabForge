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

    /// <summary>The same glyph placed on its text line (see <see cref="Top"/>).</summary>
    public DigitFeatures At(float top, float bottom) => new(Grid, Aspect, Holes, top, bottom);

    /// <summary>Features of a tight cut of ink values (0 paper .. 1 ink), <paramref name="w"/> x <paramref name="h"/>.</summary>
    public static DigitFeatures From(float[] ink, int w, int h)
    {
        var nw = Math.Clamp((int)Math.Round(w * (double)GridRows / h), 1, GridColumns);
        var scaled = Resample(Resample(ink, w, h, nw, true), nw, h, GridRows, false);
        var grid = new float[Size];
        var x0 = (GridColumns - nw) / 2;
        for (var y = 0; y < GridRows; y++)
            for (var x = 0; x < nw; x++) grid[y * GridColumns + x0 + x] = scaled[y * nw + x];
        return new DigitFeatures(grid, w / (float)h, CountHoles(ink, w, h));
    }

    /// <summary>Area-average resampling along one axis (<paramref name="across"/>: x) to <paramref name="n"/> cells.</summary>
    private static float[] Resample(float[] src, int w, int h, int n, bool across)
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

    /// <summary>Background areas (ink below half) enclosed by ink and not touching the cut's edge, at least 1/150 of its area.</summary>
    private static int CountHoles(float[] ink, int w, int h)
    {
        int pw = w + 2, ph = h + 2;
        var seen = new bool[pw * ph];
        bool Background(int x, int y) => x == 0 || y == 0 || x == pw - 1 || y == ph - 1 || ink[(y - 1) * w + x - 1] < 0.5f;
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
            if (!seen[i] && Background(i % pw, i / pw) && Flood(i) >= Math.Max(2, w * h / 150)) holes++;
        return holes;
    }
}

// Owns: telling fret glyphs apart: 0-9, X (dead note) and the brackets of a ghost note, by the nearest template per class (cosine of the
//   centred grids, minus aspect and hole-count penalties), with the margin to the next class as the confidence; the templates are open-font
//   renders (RasterDigits.bin, written by PdfRasterTemplateTests) and the document's own confident glyphs learned during one import; the
//   same for label text (RasterLetters.bin: letters, digits, signs), where the glyph's place on its line also counts.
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

    private readonly List<(char Class, DigitFeatures Features)> _templates = new();
    private readonly string _classes;

    private DigitClassifier(string classes) => _classes = classes;

    public int TemplateCount => _templates.Count;

    /// <summary>The open-font templates embedded in the Core (none when the resource is missing: every glyph is then unsure until learned).</summary>
    public static DigitClassifier Load() => Load(ResourceName, Classes);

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

    /// <summary>The best class, its score and the margin to the best other class.</summary>
    public (char Class, float Score, float Margin) Classify(DigitFeatures f)
    {
        Span<float> best = stackalloc float[_classes.Length];
        best.Fill(float.MinValue);
        Span<int> holeMask = stackalloc int[_classes.Length];
        holeMask.Clear();
        foreach (var (cls, t) in _templates) holeMask[_classes.IndexOf(cls)] |= 1 << Math.Min(t.Holes, 3);
        foreach (var (cls, t) in _templates)
        {
            var c = _classes.IndexOf(cls);
            var dot = 0f;
            for (var i = 0; i < DigitFeatures.Size; i++) dot += f.Vector[i] * t.Vector[i];
            var score = dot - 0.5f * MathF.Abs(MathF.Log(Math.Max(0.05f, f.Aspect) / Math.Max(0.05f, t.Aspect)));
            if ((holeMask[c] & (1 << Math.Min(f.Holes, 3))) == 0) score -= 0.25f;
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
        return (_classes[first], best[first], second < 0 || best[second] == float.MinValue ? 1 : best[first] - best[second]);
    }

    public static bool IsSure((char Class, float Score, float Margin) read) => read.Margin >= SureMargin && read.Score >= SureScore;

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
    }

    private static float Dot(DigitFeatures a, DigitFeatures b)
    {
        var dot = 0f;
        for (var i = 0; i < DigitFeatures.Size; i++) dot += a.Vector[i] * b.Vector[i];
        return dot;
    }
}
