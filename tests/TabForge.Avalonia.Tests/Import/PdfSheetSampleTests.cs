using System;
using System.Runtime.CompilerServices;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using TabForge.Avalonia.Platform;
using TabForge.Services.Import;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the real-world sheet harness: when TABFORGE_SHEET_SAMPLES names a folder of free sample sheets (kept outside the repo, read-only,
//   never copied: tab, scanned tab, notation, scans, photos, small screenshots, handwriting, lute tablature; PDF, PNG, JPG, GIF), every file
//   there is imported through the app's own path (GuitarProImporter.Import, its time budget and picture decoder) and a table is written to
//   report.md beside the folder: per file its category, pages, tracks, bars, notes, flagged bars, time and the result or the refusal; SVG is
//   listed as not read. When the folder has answer keys (PdfSheetKeys: keys/<file>.json), the report also gives per file and per category
//   how many of the key's notes the import got right, right in time, and the bars with a miss the import did not flag. The test fails only
//   on a crash (an exception that is not a plain refusal, a time limit or the memory guard). TABFORGE_SHEET_SAMPLES_ONLY (file-name
//   prefixes, comma-separated) imports only those files.
// Does not own: the owner's picture files (PdfPictureSampleTests, PdfRasterImportTests) or the degraded copies (PdfPictureRobustnessTests).
// Tests: PdfSheetSampleTests (this file).
public sealed class PdfSheetSampleTests
{
    private const string Variable = "TABFORGE_SHEET_SAMPLES";
    private readonly ITestOutputHelper _output;

    public PdfSheetSampleTests(ITestOutputHelper output) => _output = output;

    private sealed class SheetSampleFactAttribute : FactAttribute
    {
        public SheetSampleFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1) : base(sourceFilePath, sourceLineNumber)
        {
            if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 })
                Skip = Variable + " is not set (the sample sheets are not in the repo)";
        }
    }

    private sealed record Row(string File, string Category, int Pages, int Tracks, int Bars, int Notes, int Flagged, double Seconds, string Result, bool Crashed)
    {
        public SheetKeyScore? Key { get; init; }

        public string Reasons { get; init; } = "";
    }

    /// <summary>The category is the word after the file's number ("12-tabscan-....png" is tabscan).</summary>
    private static string Category(string file)
    {
        var parts = Path.GetFileNameWithoutExtension(file).Split('-', 3);
        return parts.Length >= 2 ? parts[1].ToLowerInvariant() : "other";
    }

    private static Row Import(string path, string? keys, List<string> log)
    {
        var name = Path.GetFileName(path);
        var category = Category(name);
        var context = new ImportContext(new ImportGuard(CancellationToken.None, ImportGuard.TimeBudgetFor(path))) { Pictures = new SkiaPictureDecoder() };
        var watch = Stopwatch.StartNew();
        try
        {
            var song = GuitarProImporter.Import(path, context);
            var tracks = song.Tracks.Where(t => !t.IsAudio).ToList();
            var notes = tracks.Sum(t => t.Measures.Sum(m => m.Cells.Concat(m.Voice2Cells).Sum(c => c.Notes.Count)));
            var facts = context.PdfFacts;
            var review = context.PdfReview ?? Array.Empty<PdfReviewItem>();
            var reasons = string.Join(", ", review.Where(r => r.Bar > 0).GroupBy(r => r.Reason).OrderByDescending(g => g.Count()).Select(g => $"{g.Key}: {g.Count()}"));
            return new Row(name, category, facts?.Pages ?? 0, tracks.Count, tracks.Count == 0 ? 0 : tracks.Max(t => t.Measures.Count), notes, facts?.FlaggedBars ?? 0,
                watch.Elapsed.TotalSeconds, facts is null ? "imported" : $"imported ({facts.Kind})", false)
            {
                Key = PdfSheetKeys.Score(keys, name, song, review, log),
                Reasons = reasons,
            };
        }
        catch (Exception ex) when (ex is InvalidDataException or OperationCanceledException or TimeoutException or OutOfMemoryException or IOException
            or UnauthorizedAccessException or NotSupportedException)
        {
            // The reader wraps an unexpected failure in its plain refusal: that is a crash to fix, so its cause is shown.
            var inner = ex.InnerException;
            var cause = inner is null ? "" : $" (cause: {inner.GetType().Name}: {inner.Message} {inner.StackTrace?.Split('\n').FirstOrDefault()?.Trim()})";
            return new Row(name, category, 0, 0, 0, 0, 0, watch.Elapsed.TotalSeconds, $"refused: {ex.GetType().Name}: {ex.Message}{cause}", inner is not null && inner is not
                (InvalidDataException or OperationCanceledException or OutOfMemoryException))
            {
                // A refusal is told to the reader, so its bars count as flagged; it reads none of the key's notes.
                Key = PdfSheetKeys.Score(keys, name, null, null, log),
            };
        }
        catch (Exception ex)
        {
            return new Row(name, category, 0, 0, 0, 0, 0, watch.Elapsed.TotalSeconds, $"CRASH: {ex.GetType().Name}: {ex.Message} {ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}", true);
        }
    }

    private static string KeyCell(SheetKeyScore? key) => key is null ? "no key | | "
        : key.NoMusic ? $"no music: {(key.Extra == 0 ? "none read" : $"{key.Extra} notes read")} | | {key.UnflaggedMissBars} of 1"
        : key.Empty ? $"no notes keyed{(key.Extra > 0 ? $" (+{key.Extra} read)" : "")} | | {key.UnflaggedMissBars} of {key.Bars} bars"
        : $"{key.Right}/{key.Expected} ({100 * key.Accuracy:0.#}%{(key.Extra > 0 ? $", +{key.Extra}" : "")}) | {key.Timed}/{key.TimedOf} ({100 * key.TimedAccuracy:0.#}%) | "
          + $"{key.UnflaggedMissBars} of {key.Bars} bars";

    private static string KeyColumns(List<SheetKeyScore> keys)
    {
        if (keys.Count == 0) return "0 | | | ";
        var sum = SheetKeyScore.Sum(keys);
        return $"{keys.Count} | {sum.Right}/{sum.Expected} ({100 * sum.Accuracy:0.#}%{(sum.Extra > 0 ? $", +{sum.Extra}" : "")}) | {sum.Timed}/{sum.TimedOf} ({100 * sum.TimedAccuracy:0.#}%) | "
            + $"{sum.UnflaggedMissBars} of {sum.Bars} bars";
    }

    private static string Cell(string text) => text.Replace("|", "/", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    /// <summary>Every sample sheet present imports or is refused plainly; the table goes to report.md beside the folder.</summary>
    [SheetSampleFact]
    public void EverySampleSheetImportsOrIsRefusedPlainly()
    {
        var folder = Environment.GetEnvironmentVariable(Variable)!;
        Assert.True(Directory.Exists(folder), folder);
        var files = Directory.GetFiles(folder).Where(f => !Path.GetFileName(f).StartsWith('.')).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var keys = PdfSheetKeys.Folder(folder);
        var only = Environment.GetEnvironmentVariable(Variable + "_ONLY");
        if (only is { Length: > 0 })
            files = files.Where(f => only.Split(',').Any(o => Path.GetFileName(f).StartsWith(o.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();
        var rows = new List<Row>();
        foreach (var path in files)
        {
            var log = new List<string>();
            var row = Import(path, keys, log);
            rows.Add(row);
            _output.WriteLine($"{row.File}: {row.Category}, pages {row.Pages}, tracks {row.Tracks}, bars {row.Bars}, notes {row.Notes}, flagged {row.Flagged}, "
                + $"{row.Seconds:0.0} s, {row.Result}; key {KeyCell(row.Key)}; flags {row.Reasons}{(row.Key?.Facts is { Length: > 0 } facts ? "; key/read " + facts : "")}");
            foreach (var line in log) _output.WriteLine(line);
        }
        var report = new StringBuilder();
        report.AppendLine($"# Sample sheet import report ({DateTime.Now:yyyy-MM-dd HH:mm}, {rows.Count} files)");
        report.AppendLine();
        report.AppendLine(keys is null ? "No answer keys found (put keys/<file>.json beside the sheets folder, or set TABFORGE_SHEET_KEYS)."
            : $"Answer keys: {keys}. Key notes = notes right / notes in the key's bars (extra notes read); in time = right and starting where the key puts them; "
            + "unflagged = bars with a wrong, missing or extra note that the import did not flag; key matched at = the track, start bar or octave the key was "
            + "scored at when not the key's own track from the first bar of the key's page (PdfSheetKeys). A refused import reads none of the key's notes; "
            + "a key with no readable bar is not scored.");
        report.AppendLine();
        report.AppendLine("| Category | Files | Imported | Refused | Not read | Bars | Notes | Flagged bars | Time (s) | Keyed | Key notes | In time | Unflagged misses |");
        report.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var group in rows.GroupBy(r => r.Category).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var imported = group.Where(r => r.Result.StartsWith("imported", StringComparison.Ordinal)).ToList();
            report.AppendLine($"| {group.Key} | {group.Count()} | {imported.Count} | {group.Count(r => r.Result.StartsWith("refused", StringComparison.Ordinal) || r.Crashed)} | "
                + $"{group.Count(r => r.Result.StartsWith("not read", StringComparison.Ordinal))} | {imported.Sum(r => r.Bars)} | {imported.Sum(r => r.Notes)} | "
                + $"{imported.Sum(r => r.Flagged)} | {group.Sum(r => r.Seconds):0.0} | {KeyColumns(group.Select(r => r.Key).OfType<SheetKeyScore>().ToList())} |");
        }
        report.AppendLine();
        var keyed = rows.Select(r => r.Key).OfType<SheetKeyScore>().ToList();
        if (keyed.Count > 0) report.AppendLine($"All keyed sheets: {KeyColumns(keyed).Replace(" | ", "; ", StringComparison.Ordinal)}.").AppendLine();
        report.AppendLine("| File | Category | Pages | Tracks | Bars | Notes | Flagged bars | Time (s) | Key notes | In time | Unflagged misses | Key matched at | Result |");
        report.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var r in rows)
            report.AppendLine($"| {Cell(r.File)} | {r.Category} | {r.Pages} | {r.Tracks} | {r.Bars} | {r.Notes} | {r.Flagged} | {r.Seconds:0.0} | {KeyCell(r.Key)} | "
                + $"{Cell(r.Key?.Choice ?? "")} | {Cell(r.Result)} |");
        var stated = rows.Where(r => r.Key?.Facts is { Length: > 0 }).ToList();
        if (stated.Count > 0)
        {
            report.AppendLine().AppendLine("Sheet facts the key states, as key/import:").AppendLine();
            foreach (var r in stated) report.AppendLine($"- {r.File}: {r.Key!.Facts}");
        }
        var target = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar))!, "report.md");
        File.WriteAllText(target, report.ToString());
        _output.WriteLine("report: " + target);
        var crashed = rows.Where(r => r.Crashed).ToList();
        Assert.True(crashed.Count == 0, string.Join("; ", crashed.Select(r => $"{r.File}: {r.Result}")));
    }
}
