using System.Text;
using TabForge.Audio;

namespace TabForge.Features.DrumsToTab;

// Owns: the Drums to tab pipeline the window runs off the UI thread (decode the file to mono, tell a full song from drums alone,
//   separate the drums of a full song, find the hits, build the grid) and the
//   plain-text drum tab of the first bars the window previews.
// Does not own: the analysis (DrumHitDetector, DrumGrid) or writing the song (DrumImport).
public static class DrumTranscriber
{
    /// <summary>Longest recording read (a song with a long tail, not a whole album).</summary>
    public const double MaxSeconds = 20 * 60;

    public static readonly string[] Extensions = { ".wav", ".mp3", ".flac", ".ogg", ".aif", ".aiff", ".m4a", ".wma" };

    /// <summary>Stages reported with progress (0..1 over the whole run).</summary>
    public const string Reading = "Reading the recording…", Separating = "Separating the drums from the song…", FindingHits = "Finding hits…", FindingBeat = "Finding the beat and tempo…", Placing = "Placing hits on the grid…";

    /// <summary>A recording as read: mono samples, its length and loudness outline (peaks 0..1) for the file row, and whether it sounds
    /// like a full song (other instruments present) rather than drums alone.</summary>
    public sealed record Recording(float[] Mono, int Rate, double Seconds, float[] Peaks, bool LooksLikeFullSong);

    /// <summary>What a run found, with the recording's length and an outline of its loudness (peaks 0..1) for the file row.</summary>
    public sealed record Result(DrumTranscription Found, double Seconds, float[] Peaks);

    /// <summary>Reads <paramref name="file"/> and tells whether it is a full song. Throws for a file that cannot be read.</summary>
    public static Recording Read(string file, CancellationToken cancel)
    {
        var (mono, rate) = ReadMono(file, cancel);
        cancel.ThrowIfCancellationRequested();
        return new Recording(mono, rate, mono.Length / (double)rate, Peaks(mono, 300), DrumMixDetector.IsFullSong(mono, rate));
    }

    /// <summary>Finds the hits and grid of <paramref name="recording"/>. With <paramref name="fullSong"/> the drums are first separated from
    /// the rest of the mix (Windows, when the model ships).</summary>
    public static Result Analyse(Recording recording, bool fullSong, IProgress<(string Stage, double Fraction)>? progress, CancellationToken cancel,
        DrumMethod method = DrumMethod.Neural)
    {
        var (mono, rate) = (recording.Mono, recording.Rate);
        var hitsFrom = 0.0;
        if (fullSong && CanSeparate)
        {
            // Separation is slow: done once per recording and kept, so switching the method re-reads only the drums.
            if (!Separated.TryGetValue(recording, out var drums))
            {
                progress?.Report((Separating, 0));
                drums = SeparateDrums(mono, rate, new Progress<double>(f => progress?.Report((Separating, 0.65 * f))), cancel);
                Separated.AddOrUpdate(recording, drums);
            }
            mono = drums;
            rate = 44100;
            hitsFrom = 0.65;
        }
        progress?.Report((FindingHits, hitsFrom));
        var hits = DrumHitDetector.Detect(mono, rate, new Progress<double>(f => progress?.Report((FindingHits, hitsFrom + (0.85 - hitsFrom) * f))), cancel, method);
        progress?.Report((FindingBeat, 0.85));
        cancel.ThrowIfCancellationRequested();
        var found = DrumGrid.Build(hits, method);
        progress?.Report((Placing, 1));
        return new Result(found, recording.Seconds, recording.Peaks);
    }

    // Weak: the separated drums live exactly as long as the window keeps its Recording, so no song stays in memory after it closes.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Recording, float[]> Separated = new();

    /// <summary>Read then analyse in one call; a null <paramref name="fullSong"/> follows what the recording sounds like.</summary>
    public static Result Run(string file, bool? fullSong, IProgress<(string Stage, double Fraction)>? progress, CancellationToken cancel)
    {
        progress?.Report((Reading, 0));
        var recording = Read(file, cancel);
        return Analyse(recording, fullSong ?? recording.LooksLikeFullSong, progress, cancel);
    }

    /// <summary>True when full songs can have their drums separated first (the model ships with this build).</summary>
#if WINDOWS
    public static bool CanSeparate => DrumSeparator.IsAvailable;
    /// <summary>True when less memory is free than separating a song needs, so the window can say it may be slow.</summary>
    public static bool SeparationLowMemory => DrumSeparator.LowMemory;
    private static float[] SeparateDrums(float[] mono, int rate, IProgress<double> progress, CancellationToken cancel) => DrumSeparator.Separate(mono, rate, progress, cancel);
#else
    public static bool CanSeparate => false;
    public static bool SeparationLowMemory => false;
    private static float[] SeparateDrums(float[] mono, int rate, IProgress<double> progress, CancellationToken cancel) => mono;
#endif

    private static float[] Peaks(float[] mono, int count)
    {
        var peaks = new float[count];
        var per = Math.Max(1, mono.Length / count);
        for (var i = 0; i < count; i++)
        {
            float top = 0;
            for (var j = i * per; j < Math.Min(mono.Length, (i + 1) * per); j++) top = MathF.Max(top, MathF.Abs(mono[j]));
            peaks[i] = top;
        }
        var max = peaks.Max();
        if (max > 0) for (var i = 0; i < count; i++) peaks[i] /= max;
        return peaks;
    }

    /// <summary>The grid named for the facts line: the finest division most beats use.</summary>
    public static string GridName(DrumTranscription found)
    {
        var used = found.Notes.Where(n => n.Division > 1).GroupBy(n => n.Division).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        return used switch { 0 or 1 => "Quarters", 2 => "8ths", 4 => "16ths", 8 => "32nds", 16 => "64ths", 3 => "8th triplets", 6 => "16th triplets", _ => "32nd triplets" };
    }

    private static (float[] Mono, int Rate) ReadMono(string file, CancellationToken cancel)
    {
        using var source = new NAudioMediaSource(file);
        var channels = Math.Max(1, source.Channels);
        var limit = (long)(Math.Min(source.TotalSeconds > 0 ? source.TotalSeconds + 1 : MaxSeconds, MaxSeconds) * source.SampleRate);
        var mono = new List<float>((int)Math.Min(limit, int.MaxValue / 2));
        var buffer = new float[channels * 16384];
        int read;
        while (mono.Count < limit && (read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancel.ThrowIfCancellationRequested();
            for (var i = 0; i + channels <= read; i += channels)
            {
                float s = 0;
                for (var c = 0; c < channels; c++) s += buffer[i + c];
                mono.Add(s / channels);
            }
        }
        if (mono.Count == 0) throw new InvalidDataException("The file holds no audio.");
        return (mono.ToArray(), source.SampleRate);
    }

    private static readonly (string Label, DrumPiece[] Pieces, char Normal)[] Lines =
    {
        ("CC", new[] { DrumPiece.Crash }, 'x'), ("RD", new[] { DrumPiece.Ride }, 'x'), ("HH", new[] { DrumPiece.HatClosed, DrumPiece.HatOpen }, 'x'),
        ("SD", new[] { DrumPiece.Snare }, 'o'), ("T1", new[] { DrumPiece.TomHigh }, 'o'), ("T2", new[] { DrumPiece.TomMid }, 'o'),
        ("T3", new[] { DrumPiece.TomLow }, 'o'), ("FT", new[] { DrumPiece.TomFloor }, 'o'), ("BD", new[] { DrumPiece.Kick }, 'o'),
    };

    /// <summary>The first <paramref name="bars"/> bars as a text drum tab, one line per piece that plays in them, sixteenths (or the finest
    /// division used): X accent, x or o normal, g ghost, O open hi-hat.</summary>
    public static string Preview(DrumTranscription found, int bars)
    {
        var notes = found.Notes.Where(n => n.Bar < bars).ToList();
        if (notes.Count == 0) return "";
        var per = notes.Select(n => n.Division).Aggregate(4, Lcm);
        if (per > 12) per = 4;
        var width = found.BeatsPerBar * per;
        var sb = new StringBuilder();
        foreach (var (label, pieces, normal) in Lines)
        {
            if (!notes.Any(n => pieces.Contains(n.Piece))) continue;
            var row = Enumerable.Range(0, bars).Select(_ => Enumerable.Repeat('-', width).ToArray()).ToArray();
            foreach (var n in notes.Where(n => pieces.Contains(n.Piece)))
            {
                var col = n.Beat * per + (int)Math.Round(n.Step * per / (double)n.Division);
                if (col >= width) continue;
                row[n.Bar][col] = n.Piece == DrumPiece.HatOpen ? 'O' : n.Velocity < 45 ? 'g' : n.Velocity >= 120 ? 'X' : normal;
            }
            sb.Append(label).Append(" |").Append(string.Join("|", row.Select(r => new string(r)))).Append("|\n");
        }
        return sb.ToString().TrimEnd('\n');
    }

    private static int Lcm(int a, int b) { int x = a, y = b; while (y != 0) (x, y) = (y, x % y); return a / x * b; }
}
