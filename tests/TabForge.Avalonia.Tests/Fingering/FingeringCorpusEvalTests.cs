using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using TabForge.Models;
using TabForge.Services.Editing;
using TabForge.Services.Fingering;
using TabForge.Services.Import;
using TabForge.Services.Midi;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the opt-in corpus evaluation of the fingering engine (design D section 5.6): every guitar and bass track of the sample files is
//   stripped and re-fingered by method 1 (lowest fret, today's MIDI import), 3 (NoteMapper re-fret without source hints) and 4 (the engine,
//   rules only); exact and same-string matches and time per 10 000 notes go to a text report in the temp folder. Asserts nothing.
// Env: TABFORGE_SAMPLES_DIR = the folder to scan; without it the test returns at once. The owner runs it.
// Does not own: the engine's pass/fail checks (the other Fingering test classes) or the sample files.
// Tests: this class (a report, no assertion).
public sealed class FingeringCorpusEvalTests(ITestOutputHelper output)
{
    private static readonly string[] Extensions = [".gp3", ".gp4", ".gp5", ".gpx", ".gp"];
    private const int Methods = 3;
    private static readonly string[] MethodNames = ["1 lowest fret", "3 NoteMapper", "4 engine rules"];

    private sealed class Score
    {
        public long Notes;
        public readonly long[] Exact = new long[Methods], SameString = new long[Methods];
        public readonly double[] Ms = new double[Methods];
    }

    [Fact]
    public void Evaluate_the_fingering_methods_on_the_corpus()
    {
        var dir = Environment.GetEnvironmentVariable("TABFORGE_SAMPLES_DIR");
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) { output.WriteLine("TABFORGE_SAMPLES_DIR not set: skipped"); return; }
        var files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.Ordinal).ToList();
        var scores = new Dictionary<string, Score> { ["guitar"] = new(), ["bass"] = new() };
        var failures = new List<string>();
        foreach (var path in files)
        {
            try
            {
                foreach (var track in GuitarProImporter.Import(path, new ImportContext()).Tracks)
                    if (!track.IsDrumTrack && track.StringTunings.Count > 0 && track.Kind is TrackKind.Guitar or TrackKind.Bass)
                        Evaluate(track, scores[track.Kind == TrackKind.Bass ? "bass" : "guitar"]);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { failures.Add($"{Path.GetRelativePath(dir, path)}: {ex.GetType().Name}: {ex.Message}"); }
        }

        var report = new StringBuilder($"Fingering evaluation {DateTime.Now:yyyy-MM-dd HH:mm}, {files.Count} files, {failures.Count} failed\n");
        foreach (var (kind, s) in scores)
        {
            report.AppendLine($"\n{kind}: {s.Notes} notes");
            for (var m = 0; m < Methods; m++)
                report.AppendLine($"  {MethodNames[m],-16} exact {Pct(s.Exact[m], s.Notes)}  same string {Pct(s.SameString[m], s.Notes)}  " +
                    $"{(s.Notes == 0 ? 0 : s.Ms[m] * 10_000 / s.Notes):F1} ms per 10 000 notes");
        }
        foreach (var f in failures) report.AppendLine("failed: " + f);
        var file = Path.Combine(Path.GetTempPath(), $"TabForge-fingering-eval-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        File.WriteAllText(file, report.ToString());
        output.WriteLine(report.ToString());
        output.WriteLine("report: " + file);
    }

    private static string Pct(long part, long whole) => whole == 0 ? "-" : $"{100.0 * part / whole,5:F1} %";

    private static void Evaluate(TrackModel track, Score score)
    {
        var cells = track.Measures.SelectMany(m => m.Cells.Concat(m.Voice2Cells)).Where(c => c.Notes.Count > 0).ToList();
        var notes = cells.SelectMany(c => c.Notes).ToList();
        if (notes.Count == 0) return;
        var truth = notes.Select(n => (n.StringIndex, n.Fret)).ToList();
        score.Notes += notes.Count;

        var clock = Stopwatch.StartNew();
        var lowest = new List<(int, int)>(notes.Count);
        foreach (var cell in cells)
        {
            var used = new HashSet<int>();
            var placed = new Dictionary<TabNote, (int, int)>();
            foreach (var n in cell.Notes.OrderByDescending(n => n.MidiValue))
            {
                var p = MidiClipToTab.StringNote(track, n.MidiValue, used);
                placed[n] = p is null ? (-1, -1) : (p.StringIndex, p.Fret);
                if (p is not null) used.Add(p.StringIndex);
            }
            lowest.AddRange(cell.Notes.Select(n => placed[n]));
        }
        Tally(score, 0, truth, lowest, clock.Elapsed.TotalMilliseconds);

        clock.Restart();
        var target = InstrumentLayout.Of(track);
        var hintless = target with { StringTunings = Array.Empty<int>(), EffectiveCapos = null };
        var stripped = cells.Select(c => { var copy = c.Clone(); foreach (var n in copy.Notes) { n.StringIndex = -1; n.Fret = 0; } return copy; }).ToList();
        var mapped = NoteMapper.Map(hintless, target, stripped).Beats;
        var refret = new List<(int, int)>(notes.Count);
        for (var c = 0; c < cells.Count; c++)
            foreach (var n in cells[c].Notes)
                refret.Add(mapped[c].Notes.FirstOrDefault(x => x.MidiValue == n.MidiValue) is { } x ? (x.StringIndex, x.Fret) : (-1, -1));
        Tally(score, 1, truth, refret, clock.Elapsed.TotalMilliseconds);

        clock.Restart();
        // MIDI-like: no written fingers or harmonics, which the adapter would keep as they are.
        foreach (var n in notes) { n.StringIndex = 0; n.Fret = 0; n.LeftHandFinger = null; n.HarmonicFret = null; }
        TrackFingering.Apply(track, 0, track.Measures.Count - 1, new FingeringOptions());
        Tally(score, 2, truth, notes.Select(n => (n.StringIndex, n.Fret)).ToList(), clock.Elapsed.TotalMilliseconds);
    }

    private static void Tally(Score score, int method, List<(int S, int F)> truth, List<(int S, int F)> guess, double ms)
    {
        for (var i = 0; i < truth.Count; i++)
        {
            if (guess[i] == truth[i]) score.Exact[method]++;
            if (guess[i].S == truth[i].S) score.SameString[method]++;
        }
        score.Ms[method] += ms;
    }
}
