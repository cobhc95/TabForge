using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using TabForge.Avalonia.Platform;
using TabForge.Services.Import;
using Xunit;
using Xunit.Abstractions;

namespace TabForge.Avalonia.Tests;

// Owns: the real-world sheet harness: when TABFORGE_SHEET_SAMPLES names a folder of free sample sheets (kept outside the repo, read-only,
//   never copied: tab, scanned tab, notation, scans, photos, small screenshots, handwriting, lute tablature; PDF, PNG, JPG, GIF), every file
//   there is imported through the app's own path (GuitarProImporter.Import, its time budget and picture decoder) and a table is written to
//   report.md beside the folder: per file its category, pages, tracks, bars, notes, flagged bars, time and the result or the refusal; SVG is
//   listed as not read. The test fails only on a crash (an exception that is not a plain refusal, a time limit or the memory guard).
// Does not own: the owner's picture files (PdfPictureSampleTests, PdfRasterImportTests) or the degraded copies (PdfPictureRobustnessTests).
// Tests: PdfSheetSampleTests (this file).
public sealed class PdfSheetSampleTests
{
    private const string Variable = "TABFORGE_SHEET_SAMPLES";
    private readonly ITestOutputHelper _output;

    public PdfSheetSampleTests(ITestOutputHelper output) => _output = output;

    private sealed class SheetSampleFactAttribute : FactAttribute
    {
        public SheetSampleFactAttribute()
        {
            if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 })
                Skip = Variable + " is not set (the sample sheets are not in the repo)";
        }
    }

    private sealed record Row(string File, string Category, int Pages, int Tracks, int Bars, int Notes, int Flagged, double Seconds, string Result, bool Crashed);

    /// <summary>The category is the word after the file's number ("12-tabscan-....png" is tabscan).</summary>
    private static string Category(string file)
    {
        var parts = Path.GetFileNameWithoutExtension(file).Split('-', 3);
        return parts.Length >= 2 ? parts[1].ToLowerInvariant() : "other";
    }

    private static Row Import(string path)
    {
        var name = Path.GetFileName(path);
        var category = Category(name);
        if (Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase))
            return new Row(name, category, 0, 0, 0, 0, 0, 0, "not read: SVG is not a supported picture", false);
        var context = new ImportContext(new ImportGuard(CancellationToken.None, ImportGuard.TimeBudgetFor(path))) { Pictures = new SkiaPictureDecoder() };
        var watch = Stopwatch.StartNew();
        try
        {
            var song = GuitarProImporter.Import(path, context);
            var tracks = song.Tracks.Where(t => !t.IsAudio).ToList();
            var notes = tracks.Sum(t => t.Measures.Sum(m => m.Cells.Sum(c => c.Notes.Count)));
            var facts = context.PdfFacts;
            return new Row(name, category, facts?.Pages ?? 0, tracks.Count, tracks.Count == 0 ? 0 : tracks.Max(t => t.Measures.Count), notes, facts?.FlaggedBars ?? 0,
                watch.Elapsed.TotalSeconds, facts is null ? "imported" : $"imported ({facts.Kind})", false);
        }
        catch (Exception ex) when (ex is InvalidDataException or OperationCanceledException or TimeoutException or OutOfMemoryException or IOException
            or UnauthorizedAccessException or NotSupportedException)
        {
            // The reader wraps an unexpected failure in its plain refusal: that is a crash to fix, so its cause is shown.
            var inner = ex.InnerException;
            var cause = inner is null ? "" : $" (cause: {inner.GetType().Name}: {inner.Message} {inner.StackTrace?.Split('\n').FirstOrDefault()?.Trim()})";
            return new Row(name, category, 0, 0, 0, 0, 0, watch.Elapsed.TotalSeconds, $"refused: {ex.GetType().Name}: {ex.Message}{cause}", inner is not null && inner is not
                (InvalidDataException or OperationCanceledException or OutOfMemoryException));
        }
        catch (Exception ex)
        {
            return new Row(name, category, 0, 0, 0, 0, 0, watch.Elapsed.TotalSeconds, $"CRASH: {ex.GetType().Name}: {ex.Message} {ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}", true);
        }
    }

    private static string Cell(string text) => text.Replace("|", "/", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    /// <summary>Every sample sheet present imports or is refused plainly; the table goes to report.md beside the folder.</summary>
    [SheetSampleFact]
    public void EverySampleSheetImportsOrIsRefusedPlainly()
    {
        var folder = Environment.GetEnvironmentVariable(Variable)!;
        Assert.True(Directory.Exists(folder), folder);
        var files = Directory.GetFiles(folder).Where(f => !Path.GetFileName(f).StartsWith('.')).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var rows = new List<Row>();
        foreach (var path in files)
        {
            var row = Import(path);
            rows.Add(row);
            _output.WriteLine($"{row.File}: {row.Category}, pages {row.Pages}, tracks {row.Tracks}, bars {row.Bars}, notes {row.Notes}, flagged {row.Flagged}, "
                + $"{row.Seconds:0.0} s, {row.Result}");
        }
        var report = new StringBuilder();
        report.AppendLine($"# Sample sheet import report ({DateTime.Now:yyyy-MM-dd HH:mm}, {rows.Count} files)");
        report.AppendLine();
        report.AppendLine("| Category | Files | Imported | Refused | Not read | Bars | Notes | Flagged bars | Time (s) |");
        report.AppendLine("|---|---|---|---|---|---|---|---|---|");
        foreach (var group in rows.GroupBy(r => r.Category).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var imported = group.Where(r => r.Result.StartsWith("imported", StringComparison.Ordinal)).ToList();
            report.AppendLine($"| {group.Key} | {group.Count()} | {imported.Count} | {group.Count(r => r.Result.StartsWith("refused", StringComparison.Ordinal) || r.Crashed)} | "
                + $"{group.Count(r => r.Result.StartsWith("not read", StringComparison.Ordinal))} | {imported.Sum(r => r.Bars)} | {imported.Sum(r => r.Notes)} | "
                + $"{imported.Sum(r => r.Flagged)} | {group.Sum(r => r.Seconds):0.0} |");
        }
        report.AppendLine();
        report.AppendLine("| File | Category | Pages | Tracks | Bars | Notes | Flagged bars | Time (s) | Result |");
        report.AppendLine("|---|---|---|---|---|---|---|---|---|");
        foreach (var r in rows)
            report.AppendLine($"| {Cell(r.File)} | {r.Category} | {r.Pages} | {r.Tracks} | {r.Bars} | {r.Notes} | {r.Flagged} | {r.Seconds:0.0} | {Cell(r.Result)} |");
        var target = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar))!, "report.md");
        File.WriteAllText(target, report.ToString());
        _output.WriteLine("report: " + target);
        var crashed = rows.Where(r => r.Crashed).ToList();
        Assert.True(crashed.Count == 0, string.Join("; ", crashed.Select(r => $"{r.File}: {r.Result}")));
    }
}
