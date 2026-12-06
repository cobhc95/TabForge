namespace TabForge.Services.Import;

// Owns: a PDF font's embedded program (FontFile3 CFF or FontFile2 TrueType) and the way a character code reaches one of its glyphs:
//   the /Differences name, the program's own encoding or cmap, or a CID through CIDToGIDMap; outlines are cached per code.
// Does not own: reading the programs (CffOutlines, TrueTypeOutlines), the font dictionary (PdfContent.Text) or painting (VectorPainter).
// Tests: VectorPainterTests.
/// <summary>The outlines of one PDF font's glyphs, for painting a vector page into a picture.</summary>
internal sealed class PdfFontProgram
{
    private const int MaxCached = 4_096;
    private readonly CffOutlines? _cff;
    private readonly TrueTypeOutlines? _trueType;
    private readonly byte[]? _cidToGlyph;
    private readonly bool _cid;
    private readonly Dictionary<int, List<double[]>?> _cache = new();
    private readonly object _lock = new();

    public PdfFontProgram(CffOutlines? cff, TrueTypeOutlines? trueType, bool cid, byte[]? cidToGlyph)
    {
        (_cff, _trueType, _cid, _cidToGlyph) = (cff, trueType, cid, cidToGlyph);
    }

    /// <summary>The program in a font file's bytes (CFF or TrueType), or null when it is neither.</summary>
    public static PdfFontProgram? From(byte[] program, bool cid, byte[]? cidToGlyph)
    {
        var cff = CffOutlines.Read(program);
        var trueType = cff is null ? TrueTypeOutlines.Read(program) : null;
        return cff is null && trueType is null ? null : new PdfFontProgram(cff, trueType, cid, cidToGlyph);
    }

    /// <summary>The contours (em units, y up, origin at the glyph origin) of the glyph code <paramref name="code"/> shows, or null.</summary>
    public List<double[]>? Outline(int code, string? name, Action? check = null)
    {
        lock (_lock)
        {
            if (_cache.TryGetValue(code, out var known)) return known;
        }
        // Read outside the lock (the programs are read-only), so one slow glyph does not hold up the pages painted beside it.
        var outline = Find(code, name, check);
        lock (_lock)
        {
            if (_cache.Count < MaxCached) _cache.TryAdd(code, outline);
        }
        return outline;
    }

    private List<double[]>? Find(int code, string? name, Action? check)
    {
        if (_cff is { } cff)
        {
            int glyph;
            try { glyph = _cid ? code : name is not null && cff.GlyphNamed(name) is var named and > 0 ? named : cff.GlyphOfCode(code); }
            catch (IndexOutOfRangeException ex)
            {
                Log.Trace.Error(Log.Trace.Import, "PDF CFF glyph name: " + ex.Message);
                return null;
            }
            return glyph > 0 ? cff.Outline(glyph) : null;
        }
        if (_trueType is not { } trueType) return null;
        int gid;
        if (_cid) gid = _cidToGlyph is { } map ? (2 * code + 1 < map.Length ? map[2 * code] << 8 | map[2 * code + 1] : 0) : code;
        else gid = trueType.GlyphOfCode(code);
        return gid > 0 ? trueType.Outline(gid, check) : null;
    }
}
