using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace TabForge.Services.Import;

// Owns: the sheet reader's three networks (Models/sheet-page.onnx, sheet-reader.onnx and sheet-words.onnx, TabForge's own, trained offline),
//   run on the processor by ONNX Runtime and held only while one file is read.
// Does not own: what goes in or what the answers mean (SheetPageFinder, SheetStrips, SheetDecoder, SheetHeader).
// Tests: SheetReaderTests.
internal sealed class SheetNets : IDisposable
{
    public const string PageFile = "sheet-page.onnx", ReaderFile = "sheet-reader.onnx", WordsFile = "sheet-words.onnx";
    public const string Characters = " !\"#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~♯♭½♩①②③④⑤⑥⑦⑧→";
    private const double Near = .8, Missed = .67;     // of the picture's width; of the staves on the paper
    private readonly InferenceSession _page, _reader, _words;

    /// <summary>Where the networks are: beside the app; the tool that scores them points at others through <see cref="FolderKey"/>.</summary>
    public static string Folder => AppContext.GetData(FolderKey) as string ?? Path.Combine(AppContext.BaseDirectory, "Models");
    public const string FolderKey = "TabForge.SheetNetworks";

    /// <summary>True when the networks ship with this build.</summary>
    public static bool Available => Present.Value;
    private static readonly Lazy<bool> Present = new(() => new[] { PageFile, ReaderFile, WordsFile }.All(f => File.Exists(Path.Combine(Folder, f))));

    public SheetNets(int threads)
    {
        // ONNX Runtime's official build sends usage telemetry to Microsoft unless the app turns it off; TabForge sends nothing.
        OrtEnv.Instance().DisableTelemetryEvents();
        using var options = new SessionOptions { EnableCpuMemArena = false, IntraOpNumThreads = threads };
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");   // workers sleep between steps instead of spinning
        _page = new InferenceSession(Path.Combine(Folder, PageFile), options);
        _reader = new InferenceSession(Path.Combine(Folder, ReaderFile), options);
        _words = new InferenceSession(Path.Combine(Folder, WordsFile), options);
    }

    public void Dispose()
    {
        _page.Dispose();
        _reader.Dispose();
        _words.Dispose();
    }

    private static (float[] Values, int[] Shape) Run(InferenceSession net, params (float[] Values, int[] Shape)[] inputs)
    {
        var named = net.InputNames.Zip(inputs, (name, x) => NamedOnnxValue.CreateFromTensor(name, new DenseTensor<float>(x.Values, x.Shape))).ToArray();
        using var results = net.Run(named);
        var y = (DenseTensor<float>)results[0].Value;
        return (y.Buffer.ToArray(), y.Dimensions.ToArray());
    }

    /// <summary>The staves and lines of text on a page. In a photo of a sheet of paper further away most staves are too small to be found: then
    /// they are looked for on the paper alone. Where they are found anyway the whole picture is safer, for a shadow may cut the paper in two.</summary>
    public SheetPage Page(GreyImage image)
    {
        var whole = Found(image);
        if (Closeup(whole) is > 1 and var times && Found(Set(image, times)) is var set && set.Staves.Count >= whole.Staves.Count) return set;
        if (RasterPhoto.Sheet(image) is not { } sheet || whole.Staves.Count > 0 && sheet.Width > Near * image.Width) return whole;
        var paper = Found(sheet);
        return whole.Staves.Count < Missed * paper.Staves.Count ? paper : whole;
    }

    // A clipping of a bar or two shows a staff many times the size it has on a page: how much more paper would make it look like one.
    internal static double Closeup(SheetPage page)
    {
        // A notation staff's height as a part of the width; a tab's lines stand half as far apart again.
        const double largest = .08, usual = .045, most = 4, tab = 1.5;
        var size = page.Staves.Select(s => 4 * s.Height / Math.Max(1, s.Lines - 1) / (s.Kind == SheetStaffKind.Notation ? 1 : tab) / page.Grey.Width).DefaultIfEmpty(0).Max();
        return size > largest ? Math.Min(most, size / usual) : 1;
    }

    // The picture on a larger empty sheet, where it keeps its place at the top left.
    private static GreyImage Set(GreyImage image, double times)
    {
        int w = (int)(image.Width * times), h = Math.Max(image.Height, (int)(w * .5));
        var bins = new int[256];
        foreach (var p in image.Pixels) bins[p]++;
        var pixels = new byte[w * h];
        Array.Fill(pixels, (byte)Array.IndexOf(bins, bins.Max()));
        for (var y = 0; y < image.Height; y++) image.Pixels.AsSpan(y * image.Width, image.Width).CopyTo(pixels.AsSpan(y * w));
        return new GreyImage(w, h, pixels);
    }

    private SheetPage Found(GreyImage image)
    {
        var grey = SheetLevel.Level(SheetPageFinder.Grey(image));
        var (input, rows) = SheetPageFinder.Shown(grey);
        var (answer, shape) = Run(_page, (input, new[] { 1, 1, rows, SheetPageFinder.PageAcross }));
        return SheetPageFinder.Read(grey, answer, shape[2], shape[3]);
    }

    /// <summary>One system's answers: channels by columns (<see cref="SheetAnswer"/>).</summary>
    public SheetAnswer System(float[]? notes, float[]? tab, bool typed, int width)
    {
        var (y, shape) = Run(_reader, (notes ?? new float[SheetStrips.NoteRows * width], new[] { 1, 1, SheetStrips.NoteRows, width }),
            (tab ?? new float[SheetStrips.TabRows * width], new[] { 1, 1, SheetStrips.TabRows, width }),
            (new[] { notes is null ? 0f : 1, tab is null ? 0f : 1, typed ? 1f : 0 }, new[] { 1, 3 }));
        return new SheetAnswer(y, shape[2]);
    }

    /// <summary>The text of one line: the likeliest character of every column, repeats and blanks left out.</summary>
    public string Text(SheetPlane ink)
    {
        var w = (ink.Width + 63) / 64 * 64;
        var input = new float[ink.Height * w];
        for (var r = 0; r < ink.Height; r++) ink.Values.AsSpan(r * ink.Width, ink.Width).CopyTo(input.AsSpan(r * w));
        var (y, shape) = Run(_words, (input, new[] { 1, 1, ink.Height, w }));
        int kinds = shape[1], columns = shape[2], last = 0;
        var text = new System.Text.StringBuilder();
        for (var t = 0; t < Math.Min(columns, ink.Width / 4); t++)
        {
            var best = 0;
            for (var k = 1; k < kinds; k++) if (y[k * columns + t] > y[best * columns + t]) best = k;
            if (best != last && best > 0 && best <= Characters.Length) text.Append(Characters[best - 1]);
            last = best;
        }
        return text.ToString().Trim();
    }
}

/// <summary>What the reader network says about every column (4 pixels) of a system: groups of channels in a fixed order.</summary>
internal sealed class SheetAnswer(float[] values, int columns)
{
    // The network's groups and how many channels each has; two voices, eight strings, 38 note heights.
    public const int Beat = 0, Kind = Beat + 2, Value = Kind + 2 * 4, Dots = Value + 2 * 8, Tuplet = Dots + 2 * 3, Fret = Tuplet + 2 * 7, StringVoice = Fret + 8 * 32,
        Tie = StringVoice + 8, Technique = Tie + 8, Step = Technique + 8 * 10, StepVoice = Step + 38, StepTie = StepVoice + 38, Accidental = StepTie + 38,
        Bar = Accidental + 38 * 6, Over = Bar + 4, Under = Over + 17, Key = Under + 7, Clef = Key + 15, Channels = Clef + 8;

    public int Columns => columns;
    public float this[int channel, int column] => values[channel * columns + column];
    public double Chance(int channel, int column) => 1 / (1 + Math.Exp(-Math.Clamp(this[channel, column], -30f, 30f)));

    /// <summary>A bar line is known to stand there; where the network saw one beside it, it keeps its place.</summary>
    public void SeeBar(int column)
    {
        const float sure = 4;
        if (column < 0 || column >= columns) return;
        for (var c = Math.Max(0, column - 2); c <= Math.Min(columns - 1, column + 2); c++) if (this[Bar, c] > 0) return;
        values[Bar * columns + column] = sure;
    }

    /// <summary>The largest of <paramref name="count"/> channels from <paramref name="first"/> on, counted from 0.</summary>
    public int Best(int first, int count, int column)
    {
        var best = 0;
        for (var k = 1; k < count; k++) if (this[first + k, column] > this[first + best, column]) best = k;
        return best;
    }

    /// <summary>The logs of the chances of <paramref name="count"/> channels that exclude each other.</summary>
    public double[] Logs(int first, int count, int column)
    {
        var top = double.MinValue;
        for (var k = 0; k < count; k++) top = Math.Max(top, this[first + k, column]);
        double sum = 0;
        for (var k = 0; k < count; k++) sum += Math.Exp(this[first + k, column] - top);
        var log = Math.Log(sum);
        return Enumerable.Range(0, count).Select(k => this[first + k, column] - top - log).ToArray();
    }
}
