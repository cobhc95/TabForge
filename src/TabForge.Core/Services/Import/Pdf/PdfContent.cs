using TabForge.Services.Files;

namespace TabForge.Services.Import;

// Owns: walking the page tree (inherited resources, depth and count caps, cycle guard) and interpreting each page's content stream:
//   graphics state, paths, text positioning and showing, form XObjects (nesting cap) and the area pictures cover.
// Does not own: the file structure (PdfDocument) or what the shapes mean (PdfTabLayout).
// Tests: PdfImportTests.
/// <summary>Turns PDF pages into glyphs, stroked segments and fills in page points. White paint is dropped; nothing is rendered.</summary>
internal sealed partial class PdfContent
{
    private readonly PdfDocument _doc;
    private readonly ImportContext _context;
    private readonly PdfPageSet _set = new();
    private readonly Dictionary<object, int> _fontIndex = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<object> _activeForms = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<(int, int, long, long)> _seenGlyphs = new();
    private readonly Dictionary<PdfStream, byte[]> _forms = new(ReferenceEqualityComparer.Instance);
    private PdfPage _page = new();
    private long _operators;
    /// <summary>Path points and shown characters of every page so far (InputLimits caps the document), and the bytes of the cached forms.</summary>
    private long _pathPoints, _textChars, _formBytes;
    private const long MaxCachedFormBytes = 64L * 1024 * 1024;

    private PdfContent(PdfDocument doc, ImportContext context)
    {
        _doc = doc;
        _context = context;
    }

    public static PdfPageSet Read(PdfDocument doc, ImportContext context)
    {
        var reader = new PdfContent(doc, context);
        var root = doc.Dict(doc.Trailer.GetValueOrDefault("Root")) ?? throw PdfDocument.Bad();
        var pages = new List<(Dictionary<string, object?> Page, Dictionary<string, object?>? Resources)>();
        reader.Walk(root.GetValueOrDefault("Pages"), null, 0, new HashSet<object>(ReferenceEqualityComparer.Instance), pages);
        foreach (var (page, resources) in pages) reader.ReadPage(page, resources);
        return reader._set;
    }

    private void Walk(object? node, Dictionary<string, object?>? inherited, int depth, HashSet<object> seen, List<(Dictionary<string, object?>, Dictionary<string, object?>?)> pages)
    {
        if (depth > InputLimits.MaxPdfPageTreeDepth) throw PdfDocument.Bad();
        if (_doc.Dict(node) is not { } dict) return;
        if (!seen.Add(dict)) throw PdfDocument.Bad();   // a page tree that refers back to itself
        var resources = _doc.Dict(dict.GetValueOrDefault("Resources")) ?? inherited;
        if (_doc.Resolve(dict.GetValueOrDefault("Kids")) is List<object?> kids)
        {
            foreach (var kid in kids) Walk(kid, resources, depth + 1, seen, pages);
            return;
        }
        if (pages.Count >= InputLimits.MaxPdfPages) throw PdfDocument.Bad();
        pages.Add((dict, resources));
    }

    private void ReadPage(Dictionary<string, object?> page, Dictionary<string, object?>? resources)
    {
        _context.Check();
        _page = new PdfPage();
        _set.Pages.Add(_page);
        _seenGlyphs.Clear();
        _operators = 0;
        _page.Rotate = (int)_doc.Number(page.GetValueOrDefault("Rotate"));
        if (_doc.Resolve(page.GetValueOrDefault("MediaBox")) is List<object?> { Count: 4 } box)
            _page.Area = Math.Abs((_doc.Number(box[2]) - _doc.Number(box[0])) * (_doc.Number(box[3]) - _doc.Number(box[1])));
        var contents = _doc.Resolve(page.GetValueOrDefault("Contents")) switch
        {
            PdfStream one => new List<object?> { one },
            List<object?> many => many,
            _ => new List<object?>(),
        };
        // The parts of a Contents array form one stream: an operator may continue across them.
        using var joined = new MemoryStream();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var part in contents)
        {
            if (_doc.Resolve(part) is not PdfStream stream || !seen.Add(stream)) continue;
            joined.Write(_doc.Decode(stream));
            joined.WriteByte(10);
        }
        Run(joined.ToArray(), resources, Matrix.Identity, 0);
    }

    /// <summary>One content stream (a page or a form) with its resources, under <paramref name="ctm"/>.</summary>
    private void Run(byte[] content, Dictionary<string, object?>? resources, Matrix ctm, int depth)
    {
        var state = new State { Ctm = ctm };
        var saved = new Stack<State>();
        var lexer = new PdfLexer(content, 0, content.Length, refs: false);
        var operands = new List<object?>(16);
        var path = new PathBuilder();
        var text = new TextState();
        while (lexer.More())
        {
            var token = lexer.Read();
            if (token is not PdfOp op)
            {
                if (operands.Count >= 64) throw PdfDocument.Bad();
                operands.Add(token);
                continue;
            }
            if ((++_operators & 4095) == 0) _context.Check();
            if (_operators > InputLimits.MaxPdfOperatorsPerPage) throw PdfDocument.Bad();
            if (op.Name == "BI") SkipInlineImage(lexer, state);
            else if (op.Name == "q") { if (saved.Count >= 256) throw PdfDocument.Bad(); saved.Push(state); }
            else if (op.Name == "Q") { if (saved.Count > 0) state = saved.Pop(); }
            else if (op.Name == "Do") Draw(operands, resources, state, depth);
            else if (!PathOperator(op.Name, operands, path, ref state) && !ColourOperator(op.Name, operands, ref state))
                TextOperator(op.Name, operands, resources, ref state, text);
            operands.Clear();
        }
    }

    private void SkipInlineImage(PdfLexer lexer, State state)
    {
        var entries = new List<object?>();
        while (lexer.More())
        {
            var token = lexer.Read();
            if (token is PdfOp { Name: "ID" }) { lexer.SkipInlineImage(); break; }
            if (entries.Count < 64) entries.Add(token);
        }
        object? Entry(string key, string abbreviation)
        {
            for (var i = 0; i + 1 < entries.Count; i += 2)
                if (entries[i] is PdfName { Value: var k } && (k == key || k == abbreviation)) return entries[i + 1];
            return null;
        }
        // A one-pixel image mask stretched into a bar is how some TeX drivers draw staff lines, stems and bar lines: it is a filled rectangle.
        if (Entry("ImageMask", "IM") is true && Entry("Width", "W") is 1.0 && Entry("Height", "H") is 1.0 && !IsWhite(state.FillGray))
        {
            var rule = new PathBuilder();
            var m = state.Ctm;
            rule.Move(m.Apply(0, 0)); rule.Line(m.Apply(1, 0)); rule.Line(m.Apply(1, 1)); rule.Line(m.Apply(0, 1)); rule.Close();
            AddFill(rule);
            return;
        }
        _page.ImageArea += Math.Abs(state.Ctm.A * state.Ctm.D - state.Ctm.B * state.Ctm.C);
    }

    /// <summary>Do: a picture adds the area it covers and is kept for the picture reader; a form runs its own content (nesting and cycles capped).</summary>
    private void Draw(List<object?> operands, Dictionary<string, object?>? resources, State state, int depth)
    {
        if (operands.Count < 1 || operands[^1] is not PdfName name) return;
        var xobjects = _doc.Dict(resources?.GetValueOrDefault("XObject"));
        if (_doc.Resolve(xobjects?.GetValueOrDefault(name.Value)) is not PdfStream form) return;
        var subtype = _doc.Resolve(form.Dict.GetValueOrDefault("Subtype")) as PdfName?;
        if (subtype?.Value == "Image")
        {
            _page.ImageArea += Math.Abs(state.Ctm.A * state.Ctm.D - state.Ctm.B * state.Ctm.C);
            if (_page.Images.Count < 64 && PdfImageRef.Describe(_doc, form, state.Ctm, _page.Rotate) is { } image) _page.Images.Add(image);
            return;
        }
        if (subtype?.Value != "Form") return;
        if (depth + 1 > InputLimits.MaxPdfFormNesting || !_activeForms.Add(form)) throw PdfDocument.Bad();
        try
        {
            var m = _doc.Resolve(form.Dict.GetValueOrDefault("Matrix")) is List<object?> { Count: 6 } values
                ? new Matrix(_doc.Number(values[0]), _doc.Number(values[1]), _doc.Number(values[2]), _doc.Number(values[3]), _doc.Number(values[4]), _doc.Number(values[5]))
                : Matrix.Identity;
            Run(FormContent(form), _doc.Dict(form.Dict.GetValueOrDefault("Resources")) ?? resources, m.Times(state.Ctm), depth + 1);
        }
        finally { _activeForms.Remove(form); }
    }

    /// <summary>A form's content stream, decoded once: a form drawn many times (on every page, or in a loop of Do) is not inflated and
    /// charged again. The cache keeps at most <see cref="MaxCachedFormBytes"/>; larger sets are decoded per use.</summary>
    private byte[] FormContent(PdfStream form)
    {
        if (_forms.TryGetValue(form, out var known)) return known;
        var bytes = _doc.Decode(form);
        if (_formBytes + bytes.Length <= MaxCachedFormBytes)
        {
            _forms[form] = bytes;
            _formBytes += bytes.Length;
        }
        return bytes;
    }

    private static double Num(List<object?> operands, int index) =>
        index < operands.Count && operands[index] is double d && double.IsFinite(d) ? d : 0;

    private static bool IsWhite(double gray) => gray >= 0.9;

    private bool ColourOperator(string name, List<object?> operands, ref State state)
    {
        double? gray = name switch
        {
            "G" or "g" => Num(operands, 0),
            "RG" or "rg" => Luma(operands, 0),
            "K" or "k" => Cmyk(operands),
            "CS" or "cs" => 0,
            "SC" or "SCN" or "sc" or "scn" => operands.Count(o => o is double) switch { 1 => Num(operands, 0), 3 => Luma(operands, 0), 4 => Cmyk(operands), _ => 0 },
            _ => null,
        };
        if (gray is not { } value) return false;
        if (char.IsUpper(name[0])) state.StrokeGray = value; else state.FillGray = value;
        return true;
    }

    private static double Luma(List<object?> o, int i) => 0.3 * Num(o, i) + 0.59 * Num(o, i + 1) + 0.11 * Num(o, i + 2);
    private static double Cmyk(List<object?> o) => 1 - Math.Min(1, 0.3 * Num(o, 0) + 0.59 * Num(o, 1) + 0.11 * Num(o, 2) + Num(o, 3));

    /// <summary>The graphics state the reader follows (q/Q save and restore all of it).</summary>
    private struct State
    {
        public Matrix Ctm;
        public double LineWidth;
        public double StrokeGray, FillGray;
        public int Font;
        public double FontSize, CharSpacing, WordSpacing, Leading, Rise;
        public double Scale;
        public int RenderMode;

        public State() { Ctm = Matrix.Identity; LineWidth = 1; Font = -1; Scale = 1; }
    }

    /// <summary>An affine matrix [a b c d e f] as PDF writes it (row vector times matrix).</summary>
    internal readonly record struct Matrix(double A, double B, double C, double D, double E, double F)
    {
        public static Matrix Identity => new(1, 0, 0, 1, 0, 0);

        /// <summary>This transform followed by <paramref name="then"/>.</summary>
        public Matrix Times(Matrix then) => new(
            A * then.A + B * then.C, A * then.B + B * then.D,
            C * then.A + D * then.C, C * then.B + D * then.D,
            E * then.A + F * then.C + then.E, E * then.B + F * then.D + then.F);

        public (double X, double Y) Apply(double x, double y) => (x * A + y * C + E, x * B + y * D + F);
    }
}
