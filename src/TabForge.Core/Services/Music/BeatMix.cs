// Owns: where a beat's mix changes live, across every track: the mix point on the cell, the bar's tempo (a bar tempo or a tempo point at the beat's slot, with its
//       ramp) and the question "does this bar change anything" for the timeline's marker. Also the write of a tempo to a beat for every track.
// Does not own: the dialog (MixTableWindow / MixTablePresenter), playback of the points (ScoreToMidiCompiler), reading them from files (the importers).
// Tests: no dedicated test class.
using TabForge.Models;
using TabForge.Services.Import;

namespace TabForge.Services.Music;

/// <summary>A beat's tempo: the BPM and the beats it takes to get there (0 = immediately).</summary>
public readonly record struct BeatTempo(int Tempo, int TransitionBeats);

/// <summary>Beat-level view of the mix changes of a song, over all tracks. Stateless.</summary>
public static class BeatMix
{
    private const double SlotTolerance = 0.5;

    /// <summary>The start slot of a cell of a bar (the first lane).</summary>
    public static double SlotOf(MeasureModel measure, int cell) =>
        cell >= 0 && cell < measure.Cells.Count ? MusicTime.Onsets(measure.Cells)[cell] : 0;

    /// <summary>The tempo that takes effect at <paramref name="slot"/> of the bar, from any track (the tempo is shared): a bar tempo at slot 0, or a tempo point on that slot.</summary>
    public static BeatTempo? TempoAt(SongProject project, int bar, double slot)
    {
        foreach (var track in project.Tracks)
        {
            if (bar >= track.Measures.Count) continue;
            var m = track.Measures[bar];
            if (m.MidBarTempos?.FirstOrDefault(p => Math.Abs(p.Slot - slot) < SlotTolerance) is { } point)
                return new BeatTempo(point.Tempo, (int)Math.Round(point.RampSlots / MusicTime.SlotsPerQuarter));
            if (slot < SlotTolerance && m.TempoChange is int t) return new BeatTempo(t, 0);
        }
        return null;
    }

    /// <summary>The mix point shown for a beat: the selected track's own, else one another track set for every track at that beat.</summary>
    public static MixChange? MixAt(SongProject project, int trackIndex, int bar, int cell)
    {
        if (CellMix(project, trackIndex, bar, cell) is { } own) return own;
        for (var t = 0; t < project.Tracks.Count; t++)
            if (t != trackIndex && CellMix(project, t, bar, cell) is { AllTracks: true } shared) return shared;
        return null;
    }

    /// <summary>The mix point a track itself sets on a beat (not one shared from another track), or null.</summary>
    public static MixChange? OwnMix(SongProject project, int track, int bar, int cell) => CellMix(project, track, bar, cell);

    /// <summary>
    /// The Mix Table's tabs for the beat at <paramref name="slot"/> of a bar: every track whose own beat at that slot carries a mix point, plus
    /// <paramref name="openedTrack"/> whether or not it does, in track order, as (track, cell, has its own change).
    /// </summary>
    public static List<(int Track, int Cell, bool HasChange)> TracksAt(SongProject project, int bar, double slot, int openedTrack)
    {
        var tabs = new List<(int, int, bool)>();
        for (var t = 0; t < project.Tracks.Count; t++)
        {
            if (bar >= project.Tracks[t].Measures.Count) continue;
            var measure = project.Tracks[t].Measures[bar];
            if (measure.Cells.Count == 0) continue;
            var cell = CellAt(measure, slot);
            var starts = MusicTime.Onsets(measure.Cells);
            var own = Math.Abs(starts[cell] - slot) < SlotTolerance && CellMix(project, t, bar, cell) is not null;
            if (own || t == openedTrack) tabs.Add((t, cell, own));
        }
        return tabs;
    }

    /// <summary>
    /// The instrument, volume and pan (MIDI 0..127) a track plays with just before the beat at <paramref name="slot"/> of a bar: its own settings, then every
    /// earlier mix point of its own or set for all tracks, in score order. What the Mix Table shows for a value the beat does not change.
    /// </summary>
    public static (int Program, int Volume, int Pan) InForce(SongProject project, int trackIndex, int bar, double slot)
    {
        var track = project.Tracks[trackIndex];
        var (program, volume, pan) = (track.MidiProgram, track.Volume, track.Pan);
        for (var b = 0; b <= bar; b++)
            for (var t = 0; t < project.Tracks.Count; t++)
            {
                if (b >= project.Tracks[t].Measures.Count) continue;
                var cells = project.Tracks[t].Measures[b].Cells;
                var starts = MusicTime.Onsets(cells);
                for (var c = 0; c < cells.Count; c++)
                {
                    if (b == bar && starts[c] >= slot - SlotTolerance) break;
                    if (cells[c].Mix is not { IsEmpty: false } mix || (t != trackIndex && !mix.AllTracks)) continue;
                    if (mix.Program is int p && !track.IsDrumTrack) program = p;
                    if (mix.Volume is int v) volume = GpMixerScale.StepToMixer(v);
                    if (mix.Pan is int n) pan = GpMixerScale.BalanceStepToPan(n + 8);
                }
            }
        return (program, volume, pan);
    }

    /// <summary>
    /// Gives <paramref name="copy"/>, a copy of bar <paramref name="bar"/> of one track, the marks other tracks set there for all tracks, as marks of its own:
    /// copied alone, the bar keeps the sound it plays with. A beat's own mark wins; a mark between two beats goes to the beat before it.
    /// </summary>
    public static void TakeShared(SongProject project, int trackIndex, int bar, MeasureModel copy)
    {
        if (copy.Cells.Count == 0) return;
        for (var t = 0; t < project.Tracks.Count; t++)
        {
            if (t == trackIndex || bar >= project.Tracks[t].Measures.Count) continue;
            var cells = project.Tracks[t].Measures[bar].Cells;
            if (!cells.Any(c => c.Mix is { IsEmpty: false, AllTracks: true })) continue;
            var starts = MusicTime.Onsets(cells);
            for (var c = 0; c < cells.Count; c++)
            {
                if (cells[c].Mix is not { IsEmpty: false, AllTracks: true } shared) continue;
                var target = copy.Cells[CellAt(copy, starts[c])];
                if (target.Mix is { IsEmpty: false }) continue;
                target.Mix = shared.Clone();
                target.Mix.AllTracks = false;
            }
        }
    }

    private static MixChange? CellMix(SongProject project, int track, int bar, int cell)
    {
        if (track < 0 || track >= project.Tracks.Count || bar >= project.Tracks[track].Measures.Count) return null;
        var cells = project.Tracks[track].Measures[bar].Cells;
        return cell >= 0 && cell < cells.Count && cells[cell].Mix is { IsEmpty: false } mix ? mix : null;
    }

    /// <summary>The cell of a bar whose beat starts at <paramref name="slot"/> (the last beat that starts at or before it).</summary>
    public static int CellAt(MeasureModel measure, double slot)
    {
        var starts = MusicTime.Onsets(measure.Cells);
        var cell = 0;
        for (var i = 0; i < starts.Length; i++) if (starts[i] <= slot + SlotTolerance) cell = i;
        return cell;
    }

    /// <summary>
    /// The first beat of a bar that carries a change on any track, as (track, cell): the earliest of the tempo points and the mix points, on
    /// <paramref name="preferredTrack"/> when it has the change (or when the change is a tempo, which every track shares). Null when the bar changes nothing.
    /// </summary>
    public static (int Track, int Cell)? FirstChange(SongProject project, int bar, int preferredTrack)
    {
        (double Slot, int Track, int Cell)? best = null;
        void Offer(double slot, int track, int cell)
        {
            if (best is null || slot < best.Value.Slot - SlotTolerance || (Math.Abs(slot - best.Value.Slot) < SlotTolerance && track == preferredTrack && best.Value.Track != preferredTrack))
                best = (slot, track, cell);
        }
        var own = preferredTrack >= 0 && preferredTrack < project.Tracks.Count && bar < project.Tracks[preferredTrack].Measures.Count ? preferredTrack : -1;
        for (var t = 0; t < project.Tracks.Count; t++)
        {
            if (bar >= project.Tracks[t].Measures.Count) continue;
            var m = project.Tracks[t].Measures[bar];
            var starts = MusicTime.Onsets(m.Cells);
            for (var c = 0; c < m.Cells.Count; c++) if (m.Cells[c].Mix is { IsEmpty: false }) Offer(starts[c], t, c);
            var shared = own >= 0 ? own : t;   // a tempo belongs to every track: shown on the track being edited
            if (m.TempoChange is not null) Offer(0, shared, 0);
            foreach (var p in m.MidBarTempos ?? new()) Offer(p.Slot, shared, CellAt(project.Tracks[shared].Measures[bar], p.Slot));
        }
        return best is { } b ? (b.Track, b.Cell) : null;
    }

    /// <summary>True when any track changes sound, effects or tempo anywhere in the bar.</summary>
    public static bool BarHasChange(SongProject project, int bar)
    {
        foreach (var track in project.Tracks)
        {
            if (bar >= track.Measures.Count) continue;
            var m = track.Measures[bar];
            if (m.TempoChange is not null || m.MidBarTempos is { Count: > 0 }) return true;
            if (m.Cells.Any(c => c.Mix is { IsEmpty: false }) || m.Voice2Cells.Any(c => c.Mix is { IsEmpty: false })) return true;
        }
        return false;
    }

    /// <summary>Every bar that changes something, for the timeline marker.</summary>
    public static HashSet<int> BarsWithChanges(SongProject project)
    {
        var bars = new HashSet<int>();
        var longest = project.Tracks.Count == 0 ? 0 : project.Tracks.Max(t => t.Measures.Count);
        for (var bar = 0; bar < longest; bar++) if (BarHasChange(project, bar)) bars.Add(bar);
        return bars;
    }

    /// <summary>Sets (or, when <paramref name="tempo"/> is null, removes) the tempo at a beat of a bar on every track; a ramp is a tempo point, an instant change at the bar start the bar tempo.</summary>
    public static void SetTempo(SongProject project, int bar, double slot, BeatTempo? tempo)
    {
        foreach (var track in project.Tracks)
        {
            if (bar >= track.Measures.Count) continue;
            var m = track.Measures[bar];
            m.MidBarTempos?.RemoveAll(p => Math.Abs(p.Slot - slot) < SlotTolerance);
            if (slot < SlotTolerance) m.TempoChange = null;
            if (tempo is { } t)
            {
                if (slot < SlotTolerance && t.TransitionBeats == 0) m.TempoChange = t.Tempo;
                else
                {
                    (m.MidBarTempos ??= new()).Add(new TempoPoint(Math.Round(slot, 3), t.Tempo, t.TransitionBeats * MusicTime.SlotsPerQuarter));
                    m.MidBarTempos.Sort((a, b) => a.Slot.CompareTo(b.Slot));
                }
            }
            if (m.MidBarTempos is { Count: 0 }) m.MidBarTempos = null;
        }
    }
}
