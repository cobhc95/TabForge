using TabForge.Services.Files;

namespace TabForge.Services.Import;

// Owns: PdfContent's text operators: the text and line matrices, the font and size in use, and the glyphs each show operator paints.
// Does not own: the page walk and path operators (PdfContent, PdfContent.Draw) or the font tables (PdfDocument).
// Tests: PdfImportTests, PdfHostileFontTests.
internal sealed partial class PdfContent
{
    /// <summary>The text matrix and line matrix of the text object being shown.</summary>
    private sealed class TextState
    {
        public Matrix Tm = Matrix.Identity;
        public Matrix Line = Matrix.Identity;
    }

    private void TextOperator(string name, List<object?> o, Dictionary<string, object?>? resources, ref State state, TextState text)
    {
        switch (name)
        {
            case "BT": text.Tm = text.Line = Matrix.Identity; break;
            case "Tf":
                state.Font = o.Count > 0 && o[0] is PdfName font ? FontOf(resources, font.Value) : -1;
                state.FontSize = Num(o, 1);
                break;
            case "Tm": text.Tm = text.Line = new Matrix(Num(o, 0), Num(o, 1), Num(o, 2), Num(o, 3), Num(o, 4), Num(o, 5)); break;
            case "Td": MoveLine(text, Num(o, 0), Num(o, 1)); break;
            case "TD": state.Leading = -Num(o, 1); MoveLine(text, Num(o, 0), Num(o, 1)); break;
            case "T*": MoveLine(text, 0, -state.Leading); break;
            case "TL": state.Leading = Num(o, 0); break;
            case "Tc": state.CharSpacing = Num(o, 0); break;
            case "Tw": state.WordSpacing = Num(o, 0); break;
            case "Tz": state.Scale = Num(o, 0) / 100; break;
            case "Ts": state.Rise = Num(o, 0); break;
            case "Tr": state.RenderMode = (int)Num(o, 0); break;
            case "Tj": if (o.Count > 0 && o[^1] is byte[] shown) Show(shown, state, text); break;
            case "'":
                MoveLine(text, 0, -state.Leading);
                if (o.Count > 0 && o[^1] is byte[] next) Show(next, state, text);
                break;
            case "\"":
                state.WordSpacing = Num(o, 0);
                state.CharSpacing = Num(o, 1);
                MoveLine(text, 0, -state.Leading);
                if (o.Count > 2 && o[2] is byte[] spaced) Show(spaced, state, text);
                break;
            case "TJ":
                if (o.Count == 0 || o[^1] is not List<object?> parts) break;
                foreach (var part in parts)
                {
                    if (part is byte[] piece) Show(piece, state, text);
                    else if (part is double adjust) text.Tm = new Matrix(1, 0, 0, 1, -adjust / 1000 * state.FontSize * state.Scale, 0).Times(text.Tm);
                }
                break;
        }
    }

    private static void MoveLine(TextState text, double x, double y) => text.Tm = text.Line = new Matrix(1, 0, 0, 1, x, y).Times(text.Line);

    /// <summary>Shows a string: each character's origin and size are recorded, then the text position advances by its width.</summary>
    private void Show(byte[] bytes, State state, TextState text)
    {
        var font = state.Font >= 0 ? _set.Fonts[state.Font] : null;
        var twoByte = font?.TwoByte == true;
        var visible = state.RenderMode is not (3 or 7) && !IsWhite(state.RenderMode is 1 or 5 ? state.StrokeGray : state.FillGray);
        var chars = new System.Text.StringBuilder();
        (double X, double Y, double Size)? first = null;
        for (var i = 0; i + (twoByte ? 1 : 0) < bytes.Length; i += twoByte ? 2 : 1)
        {
            if (++_textChars > InputLimits.MaxPdfTextCharsInAll) throw PdfDocument.Bad();
            var code = twoByte ? bytes[i] << 8 | bytes[i + 1] : bytes[i];
            var m = text.Tm.Times(state.Ctm);
            var origin = new Matrix(state.FontSize * state.Scale, 0, 0, state.FontSize, 0, state.Rise).Times(m);
            var size = Math.Abs(state.FontSize) * Math.Sqrt(m.C * m.C + m.D * m.D);
            if (visible && double.IsFinite(origin.E) && double.IsFinite(origin.F))
            {
                first ??= (origin.E, origin.F, size);
                chars.Append(twoByte ? '�' : (char)code);
                if (_seenGlyphs.Add((state.Font, code, (long)Math.Round(origin.E * 100), (long)Math.Round(origin.F * 100))))
                {
                    if (_page.Glyphs.Count >= InputLimits.MaxPdfGlyphsPerPage) throw PdfDocument.Bad();
                    _page.Glyphs.Add(new PdfGlyph(state.Font, code, origin.E, origin.F, size) { Linear = (origin.A, origin.B, origin.C, origin.D) });
                }
            }
            var advance = ((font?.Width(code) ?? 0.5) * state.FontSize + state.CharSpacing + (!twoByte && code == 32 ? state.WordSpacing : 0)) * state.Scale;
            text.Tm = new Matrix(1, 0, 0, 1, advance, 0).Times(text.Tm);
        }
        if (first is { } start && _page.Texts.Count < InputLimits.MaxPdfGlyphsPerPage)
            _page.Texts.Add(new PdfText(state.Font, chars.ToString(), start.X, start.Y, start.Size));
    }

    /// <summary>A Type 3 font's glyph pictures, read only when a page is painted.</summary>
    private Lazy<PdfType3Glyphs?>? Type3Of(Dictionary<string, object?> dict, string? subtype)
    {
        if (subtype != "Type3") return null;
        var doc = _doc;
        return new Lazy<PdfType3Glyphs?>(() => PdfType3Glyphs.Read(doc, dict));
    }

    /// <summary>The embedded program of a font (a Type0 font's from its descendant), read and parsed only when a page is painted.</summary>
    private Lazy<PdfFontProgram?>? ProgramOf(Dictionary<string, object?> dict, string? subtype)
    {
        var font = subtype == "Type0" && _doc.Resolve(dict.GetValueOrDefault("DescendantFonts")) is List<object?> { Count: > 0 } descendants
            ? _doc.Dict(descendants[0]) : dict;
        var descriptor = _doc.Dict(font?.GetValueOrDefault("FontDescriptor"));
        if (descriptor is null) return null;
        var file = _doc.Resolve(descriptor.GetValueOrDefault("FontFile3")) as PdfStream ?? _doc.Resolve(descriptor.GetValueOrDefault("FontFile2")) as PdfStream;
        if (file is null) return null;
        var map = _doc.Resolve(font!.GetValueOrDefault("CIDToGIDMap")) as PdfStream;
        var doc = _doc;
        return new Lazy<PdfFontProgram?>(() =>
        {
            try { return PdfFontProgram.From(doc.Decode(file), subtype == "Type0", map is null ? null : doc.Decode(map)); }
            catch (InvalidDataException ex)
            {
                Log.Trace.Error(Log.Trace.Import, "PDF font program: " + ex.Message);
                return null;
            }
        });
    }

    /// <summary>The glyph names an /Encoding dictionary's /Differences gives single-byte codes (a music font's "noteheads.s2"), or null.</summary>
    private string?[]? Differences(Dictionary<string, object?> font)
    {
        if (_doc.Dict(font.GetValueOrDefault("Encoding")) is not { } encoding || _doc.Resolve(encoding.GetValueOrDefault("Differences")) is not List<object?> list) return null;
        var names = new string?[256];
        var code = 0;
        foreach (var item in list.Take(1024))
        {
            var value = _doc.Resolve(item);
            if (value is double number) code = (int)number;
            else if (value is PdfName name && code is >= 0 and < 256) names[code++] = name.Value.Length > 64 ? name.Value[..64] : name.Value;
        }
        return names;
    }

    /// <summary>The index of a font resource in the set (each font dictionary is read once): its name, widths and code size.</summary>
    private int FontOf(Dictionary<string, object?>? resources, string name)
    {
        if (_doc.Dict(_doc.Dict(resources?.GetValueOrDefault("Font"))?.GetValueOrDefault(name)) is not { } dict) return -1;
        if (_fontIndex.TryGetValue(dict, out var known)) return known;
        var subtype = (_doc.Resolve(dict.GetValueOrDefault("Subtype")) as PdfName?)?.Value;
        var baseFont = (_doc.Resolve(dict.GetValueOrDefault("BaseFont")) as PdfName?)?.Value ?? (_doc.Resolve(dict.GetValueOrDefault("Name")) as PdfName?)?.Value ?? "";
        var widths = (_doc.Resolve(dict.GetValueOrDefault("Widths")) as List<object?>)?.Take(65_536).Select(w => _doc.Number(w)).ToArray() ?? Array.Empty<double>();
        var descriptor = _doc.Dict(dict.GetValueOrDefault("FontDescriptor"));
        var scale = 0.001;
        if (subtype == "Type3" && _doc.Resolve(dict.GetValueOrDefault("FontMatrix")) is List<object?> { Count: 6 } fm) scale = _doc.Number(fm[0], 0.001);
        var info = new PdfFontInfo(baseFont.Length > 128 ? baseFont[..128] : baseFont, widths, (int)Math.Clamp(_doc.Number(dict.GetValueOrDefault("FirstChar")), 0, 65_535),
            subtype == "Type0" ? 1000 : _doc.Number(descriptor?.GetValueOrDefault("MissingWidth"), 500), subtype == "Type0", scale) { Names = Differences(dict),
                Program = ProgramOf(dict, subtype), Bitmaps = Type3Of(dict, subtype) };
        if (_set.Fonts.Count >= 4096) throw PdfDocument.Bad();
        _set.Fonts.Add(info);
        _fontIndex[dict] = _set.Fonts.Count - 1;
        return _set.Fonts.Count - 1;
    }
}
