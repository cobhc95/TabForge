using System.Text;

namespace TabForge.Features.DrumsToTab;

public static partial class DrumTranscriber
{
    /// <summary>The grid named for the facts line: the finest division most beats use.</summary>
    public static string GridName(DrumTranscription found)
    {
        var used = found.Notes.Where(n => n.Division > 1).GroupBy(n => n.Division).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        return used switch { 0 or 1 => "Quarters", 2 => "8ths", 4 => "16ths", 8 => "32nds", 16 => "64ths", 3 => "8th triplets", 6 => "16th triplets", _ => "32nd triplets" };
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
