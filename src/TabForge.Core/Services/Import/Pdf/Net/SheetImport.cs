using TabForge.Services.Files;

namespace TabForge.Services.Import;

// Owns: handing a document's page pictures to the sheet networks and deciding whether their reading is used.
// Does not own: the reading (SheetReader), the song (SheetSongBuilder) or the picture reader it falls back on (RasterPageReader).
// Tests: SheetReaderTests.
internal static class SheetImport
{
    private const double MostUnsure = .5;

    /// <summary>The song the networks read, or null when the picture reader should read the pages instead: no networks in this build, no picture that
    /// can be decoded or parts that cannot be told apart. <paramref name="unsure"/>: the share of its bars that do not add up, when that is more than
    /// half (the picture reader may do better), else 0.</summary>
    /// <exception cref="InvalidDataException">The pages hold words and no staff.</exception>
    public static PdfImportResult? Read(PdfPageSet set, string path, ImportContext context, string kind, out double unsure)
    {
        unsure = 0;
        if (!SheetNets.Available) return null;
        var budget = context.PicturePixelsLeft;
        var misfit = SheetMisfit.None;
        try
        {
            var song = SheetReader.Read(Pictures(set, context), out misfit, context);
            if (song is not null && misfit == SheetMisfit.None)
            {
                var bars = song.Others.Prepend(song).SelectMany(p => p.Bars.Concat(p.LowerStaff ?? [])).ToList();
                var share = bars.Count(b => b.Unsure || b.Beats.Count == 0) / (double)bars.Count;
                var built = SheetSongBuilder.Build(song, set.Pages.Count, path, context, kind);
                if (share > MostUnsure) (unsure, context.PicturePixelsLeft) = (share, budget);
                return built;
            }
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            Log.Trace.Error(Log.Trace.Import, "Sheet networks: " + ex.Message);
        }
        // The picture reader would take lines of words for staves.
        if (misfit == SheetMisfit.OnlyWords) throw new InvalidDataException(PdfScoreImport.NoStaffInPictures);
        context.PicturePixelsLeft = budget;
        return null;
    }

    private static IEnumerable<GreyImage?> Pictures(PdfPageSet set, ImportContext context)
    {
        var left = InputLimits.MaxPdfImagePixelsInAll;
        foreach (var page in set.Pages)
            yield return page.Images.Where(i => i.Area >= PdfScoreImport.PictureShare * page.Area).MaxBy(i => i.Area)?.Decode(context.Pictures, ref left, context);
    }
}
