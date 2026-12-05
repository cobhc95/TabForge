using System.IO.Compression;
using System.Xml.Linq;
using TabForge.Audio.Contracts;
using TabForge.Models;

namespace TabForge.Features.TuxGuitar;

// Owns: writing a song as a TuxGuitar file (.tg: a zip holding content.xml) from the song model.
// Does not own: reading the file (TuxGuitarImporter), embedding a native copy, what a copy leaves out (Documents.TuxGuitarLosses) or the question asked before a copy is written.
// Tests: TuxGuitarTests, TuxGuitarExportFixTests.
public static class TuxGuitarExporter
{
    private const long TickPerQuarter = 2882880;
    private const double SlotTicks = TickPerQuarter / 4.0;

    public static void Save(SongProject project, string path)
    {
        RequireNotation(project);
        var bytes = ToBytes(project);
        Services.Files.FilePathPolicy.WriteAtomically(path, stream => stream.Write(bytes));
    }

    public static byte[] ToBytes(SongProject project)
    {
        RequireNotation(project);
        var tracks = project.Tracks.Where(t => !t.IsAudio).ToList();
        var doc = new XDocument(new XDeclaration("1.0", "UTF-8", "no"), BuildRoot(project, tracks));
        byte[] xmlBytes;
        using (var ms = new MemoryStream())
        {
            doc.Save(ms, SaveOptions.DisableFormatting);
            xmlBytes = ms.ToArray();
        }
        if (xmlBytes.Length > 64L * 1024 * 1024)
            throw new InvalidDataException("The song is too large to write.");
        var version = System.Text.Encoding.UTF8.GetBytes("TuxGuitar_file_format 2.0");
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            var vEntry = archive.CreateEntry("version.txt", CompressionLevel.Optimal);
            using (var vStream = vEntry.Open()) vStream.Write(version);
            var cEntry = archive.CreateEntry("content.xml", CompressionLevel.Optimal);
            using (var cStream = cEntry.Open()) cStream.Write(xmlBytes);
        }
        return zip.ToArray();
    }

    private static XElement BuildRoot(SongProject project, List<TrackModel> tracks)
    {
        var song = new XElement("TGSong",
            new XElement("name", project.Title),
            new XElement("artist", project.Artist ?? ""),
            new XElement("album", project.Album ?? ""),
            new XElement("author", project.MusicAuthor ?? ""),
            new XElement("date", ""),
            new XElement("copyright", project.Copyright ?? ""),
            new XElement("writer", project.TabAuthor ?? ""),
            new XElement("transcriber", project.LyricsAuthor ?? ""),
            new XElement("comments", project.Instructions ?? ""));
        var channelId = new Dictionary<TrackModel, int>();
        var nextId = 0;
        foreach (var track in tracks)
        {
            nextId++;
            channelId[track] = nextId;
            song.Add(BuildChannel(nextId, track));
        }
        var barCount = tracks.Count > 0 ? tracks.Max(t => t.Measures.Count) : 0;
        for (var i = 0; i < barCount; i++) song.Add(BuildHeader(project, tracks, i));
        // A bar is as long as its header's time signature says, so every track's next bar starts where the reader expects it.
        var barSlots = Enumerable.Range(0, barCount).Select(i => { var (num, den) = Signature(project, tracks, i); return 16.0 * num / Math.Max(1, den); }).ToArray();
        foreach (var track in tracks) song.Add(BuildTrack(project, track, channelId[track], barSlots));
        return new XElement("TuxGuitarFile", new XElement("TGVersion", new XAttribute("major", 2), new XAttribute("minor", 1), new XAttribute("revision", 0)), song);
    }

    private static XElement BuildChannel(int id, TrackModel track)
    {
        var isDrums = track.IsDrumTrack;
        var bank = isDrums ? 128 : track.MidiBankMsb >= 0 ? track.MidiBankMsb : 0;
        var program = isDrums ? 0 : MidiLimits.Clamp(track.MidiProgram);
        return new XElement("TGChannel",
            new XElement("id", id),
            new XElement("bank", bank),
            new XElement("program", program),
            new XElement("volume", MidiLimits.Clamp(track.Volume)),
            new XElement("balance", MidiLimits.Clamp(track.Pan)),
            new XElement("chorus", MidiLimits.Clamp(track.Chorus)),
            new XElement("reverb", MidiLimits.Clamp(track.Reverb)),
            new XElement("phaser", 0),
            new XElement("tremolo", 0),
            new XElement("name", track.InstrumentName ?? ""),
            new XElement("TGChannelParameter", new XAttribute("key", "gm-channel-1"), new XAttribute("value", Math.Clamp(track.MidiChannel, 0, 15))),
            new XElement("TGChannelParameter", new XAttribute("key", "gm-channel-2"), new XAttribute("value", Math.Clamp(track.MidiChannel, 0, 15))));
    }

    /// <summary>The time signature of bar <paramref name="index"/>: the first track that has the bar decides.</summary>
    private static (int Num, int Den) Signature(SongProject project, List<TrackModel> tracks, int index)
    {
        var reference = tracks.Select(t => t.Measures.Count > index ? t.Measures[index] : null).FirstOrDefault(m => m is not null) ?? new MeasureModel();
        return (reference.TimeSigNum ?? project.TimeSignatureNumerator, reference.TimeSigDenom ?? project.TimeSignatureDenominator);
    }

    private static XElement BuildHeader(SongProject project, List<TrackModel> tracks, int index)
    {
        var (num, denom) = Signature(project, tracks, index);
        var tempo = HeaderTempo(project, tracks, index);
        var header = new XElement("TGMeasureHeader",
            new XElement("timeSignature", new XAttribute("denominator", denom), new XAttribute("numerator", num)),
            new XElement("tempo", tempo));
        var repeatOpen = tracks.Any(t => t.Measures.Count > index && t.Measures[index].RepeatStart);
        var repeatClose = tracks.Any(t => t.Measures.Count > index && t.Measures[index].RepeatEnd);
        var repeatCount = tracks.Where(t => t.Measures.Count > index && t.Measures[index].RepeatEnd).Select(t => t.Measures[index].RepeatCount).FirstOrDefault(2);
        var altMask = 0;
        foreach (var t in tracks)
            if (t.Measures.Count > index) altMask |= t.Measures[index].AlternateEndingMask != 0 ? t.Measures[index].AlternateEndingMask : (t.Measures[index].AlternateEnding > 0 ? 1 << (t.Measures[index].AlternateEnding - 1) : 0);
        if (repeatOpen) header.Add(new XElement("repeatOpen"));
        if (repeatClose) header.Add(new XElement("repeatClose", Math.Clamp(repeatCount, 2, 8)));
        if (altMask != 0)
        {
            var alt = new XElement("repeatAlternative");
            for (var n = 0; n < 8; n++)
                if ((altMask & (1 << n)) != 0) alt.Add(new XElement("alternative", n + 1));
            header.Add(alt);
        }
        var marker = project.Markers.FirstOrDefault(m => m.MeasureIndex == index);
        if (marker is not null)
        {
            ColourHex.TryParse(marker.ColorHex, out var rgb);
            rgb = ColourHex.TryParse(marker.ColorHex, out var rgb2) ? rgb2 : new Rgba(255, 0, 0);
            header.Add(new XElement("marker", new XAttribute("B", rgb.B), new XAttribute("G", rgb.G), new XAttribute("R", rgb.R), marker.Title ?? ""));
        }
        var feel = HeaderFeel(tracks, index);
        if (feel == TripletFeels.Eighth) header.Add(new XElement("tripletFeel", "eighth"));
        else if (feel == TripletFeels.Sixteenth) header.Add(new XElement("tripletFeel", "sixteenth"));
        return header;
    }

    private static int HeaderTempo(SongProject project, List<TrackModel> tracks, int index)
    {
        var tempo = Math.Clamp(project.Tempo, Services.Files.InputLimits.MinTempo, Services.Files.InputLimits.MaxTempo);
        for (var i = 0; i <= index; i++)
        {
            var change = tracks.Select(t => t.Measures.Count > i ? t.Measures[i].TempoChange : null).FirstOrDefault(v => v is not null);
            if (change is not null) tempo = Math.Clamp(change.Value, Services.Files.InputLimits.MinTempo, Services.Files.InputLimits.MaxTempo);
        }
        return tempo;
    }

    private static string HeaderFeel(List<TrackModel> tracks, int index)
    {
        foreach (var t in tracks)
        {
            if (t.Measures.Count <= index) continue;
            var m = t.Measures[index];
            if (m.TripletFeelKind == TripletFeels.Sixteenth) return TripletFeels.Sixteenth;
            if (m.TripletFeelKind == TripletFeels.Eighth || m.TripletFeel) return TripletFeels.Eighth;
            return TripletFeels.None;
        }
        return TripletFeels.None;
    }

    private static XElement BuildTrack(SongProject project, TrackModel track, int channelId, double[] barSlots)
    {
        var barCount = barSlots.Length;
        var element = new XElement("TGTrack", new XAttribute("maxFret", Math.Clamp(track.NumberOfFrets, 12, 36)),
            new XElement("name", track.Name ?? ""),
            new XElement("channelId", channelId));
        if (track.Capo > 0) element.Add(new XElement("offset", track.Capo));
        else if (track.Transpose != 0) element.Add(new XElement("offset", track.Transpose));
        ColourHex.TryParse(track.ColorHex, out var trackRgb);
        element.Add(new XElement("color", new XAttribute("B", trackRgb.B), new XAttribute("G", trackRgb.G), new XAttribute("R", trackRgb.R)));
        if (track.IsDrumTrack)
        {
            for (var i = 0; i < 6; i++) element.Add(new XElement("TGString", 0));
        }
        else
        {
            foreach (var tuning in track.StringTunings) element.Add(new XElement("TGString", MidiLimits.Clamp(tuning)));
        }
        element.Add(new XElement("TGLyric", new XAttribute("from", 1)));
        long start = TickPerQuarter;
        string modelClef = Clefs.Guitar; string? clef = null; int? key = null;
        for (var i = 0; i < barCount; i++)
        {
            var measure = i < track.Measures.Count ? track.Measures[i] : null;
            var bar = new XElement("TGMeasure");
            // The clef and key are written on the first bar and wherever they change (the reader carries a clef forward and reads a key per bar).
            if (measure?.Clef is { Length: > 0 } own) modelClef = own;
            var barClef = MapClef(modelClef);
            if (barClef != clef) bar.Add(new XElement("clef", barClef));
            var barKey = Math.Clamp(measure?.KeySignature ?? project.KeySignature, -7, 7);
            if (barKey != key) bar.Add(new XElement("keySignature", barKey));
            (clef, key) = (barClef, barKey);
            if (measure is not null) AddBeats(bar, track, measure, start);
            start += (long)Math.Round(barSlots[i] * SlotTicks);   // the next bar starts a whole bar later, however full this one is
            element.Add(bar);
        }
        return element;
    }

    /// <summary>The beats of a bar from <paramref name="barStart"/>: one per start of a beat in either voice, each voice's gaps filled with rests.</summary>
    private static void AddBeats(XElement bar, TrackModel track, MeasureModel measure, long barStart)
    {
        var voice0 = Events(measure.Cells);
        var voice1 = Events(measure.Voice2Cells);
        foreach (var slot in voice0.Keys.Union(voice1.Keys).Order())
            bar.Add(BuildBeat(track, voice0.GetValueOrDefault(slot), voice1.GetValueOrDefault(slot), barStart + (long)Math.Round(slot * SlotTicks)));
    }

    /// <summary>A voice's beats by start (in sixteenth slots): its cells, with largest-first rests before a cell that starts after the previous one ends.</summary>
    private static SortedDictionary<double, TabCell> Events(List<TabCell> cells)
    {
        var events = new SortedDictionary<double, TabCell>();
        var cursor = 0.0;
        for (var i = 0; i < cells.Count; i++)
        {
            if (!IsContent(cells[i])) continue;
            var at = cells[i].RhythmicPosition ?? Math.Max(i, cursor);
            // Largest rests first, down to a 64th; a smaller gap is left (the reader then places the cell a hair early).
            for (var den = 1; den <= 64; den *= 2)
                while (at - cursor >= 16.0 / den - 1e-6)
                {
                    events[Math.Round(cursor, 6)] = new TabCell { DurationDenominator = den, IsRest = true };
                    cursor += 16.0 / den;
                }
            events[Math.Round(at, 6)] = cells[i];
            cursor = at + SlotsOf(cells[i]);
        }
        return events;
    }

    /// <summary>The cell's length as the reader counts it from what BuildVoice writes.</summary>
    private static double SlotsOf(TabCell cell) => TuxGuitarImporter.DurationSlots(cell.DurationDenominator, cell.Dots,
        cell.TupletNumerator > 0 ? cell.TupletNumerator : 1, cell.TupletDenominator > 0 ? cell.TupletDenominator : 1);

    private static XElement BuildBeat(TrackModel track, TabCell? cell0, TabCell? cell1, long start)
    {
        var beat = new XElement("TGBeat", new XElement("preciseStart", start));
        var text = cell0?.Text ?? cell1?.Text;
        if (!string.IsNullOrWhiteSpace(text)) beat.Add(new XElement("text", text));
        var pick = PickOf(cell0) ?? PickOf(cell1);
        if (pick is not null) beat.Add(new XElement("pickStroke", pick));
        var stroke = StrokeOf(cell0) ?? StrokeOf(cell1);
        if (stroke is not null) beat.Add(new XElement("stroke", new XAttribute("direction", stroke.Value.Direction), new XAttribute("value", stroke.Value.Value)));
        beat.Add(BuildVoice(track, cell0));
        beat.Add(BuildVoice(track, cell1));
        return beat;
    }

    private static XElement BuildVoice(TrackModel track, TabCell? cell)
    {
        if (cell is null || !IsContent(cell))
            return new XElement("voice", new XAttribute("empty", "true"), new XElement("duration", new XAttribute("value", 4), new XElement("divisionType", new XAttribute("enters", 1), new XAttribute("times", 1))));
        var durationAttrs = new List<XAttribute> { new XAttribute("value", cell.DurationDenominator) };
        if (cell.Dots == 1) durationAttrs.Add(new XAttribute("dotted", "dotted"));
        else if (cell.Dots == 2) durationAttrs.Add(new XAttribute("dotted", "doubleDotted"));
        var enters = cell.TupletNumerator > 0 ? cell.TupletNumerator : 1;
        var times = cell.TupletDenominator > 0 ? cell.TupletDenominator : 1;
        var voice = new XElement("voice", new XElement("duration", durationAttrs, new XElement("divisionType", new XAttribute("enters", enters), new XAttribute("times", times))));
        if (cell.Notes.Count == 0)
        {
            voice.SetAttributeValue("empty", "false");
            return voice;
        }
        foreach (var note in cell.Notes)
            if (!note.IsGraceNote) voice.Add(BuildNote(track, note, cell));   // a grace note rides on the note of its string (BuildNote)
        if (!voice.Elements("note").Any()) voice.SetAttributeValue("empty", "false");
        return voice;
    }

    private static XElement BuildNote(TrackModel track, TabNote note, TabCell cell)
    {
        var element = new XElement("note", new XAttribute("string", note.StringIndex + 1), new XAttribute("value", note.Fret), new XAttribute("velocity", MidiLimits.Clamp(note.Velocity)));
        if (note.Tied) element.SetAttributeValue("tiedNote", "true");
        var grace = cell.Notes.FirstOrDefault(n => n.IsGraceNote && n.StringIndex == note.StringIndex);
        if (grace is not null)
        {
            element.Add(new XElement("grace", new XAttribute("dead", grace.Dead ? "true" : "false"), new XAttribute("duration", 64),
                new XAttribute("dynamic", MidiLimits.Clamp(grace.Velocity)), new XAttribute("fret", grace.Fret),
                new XAttribute("onBeat", grace.GraceBeforeBeat ? "false" : "true"),
                new XAttribute("transition", grace.Techniques.Contains("Slide") ? "slide" : grace.Techniques.Contains("Bend") ? "bend" : "none")));
        }
        if (cell.Accent == 1 && note.Techniques.Contains("Accent")) element.Add(new XElement("accentuatedNote"));
        else if (cell.Accent == 2 && note.Techniques.Contains("HeavyAccent")) element.Add(new XElement("heavyAccentuatedNote"));
        else if (cell.Accent == 1) element.Add(new XElement("accentuatedNote"));
        else if (cell.Accent == 2) element.Add(new XElement("heavyAccentuatedNote"));
        if (note.Dead) element.Add(new XElement("deadNote"));
        var t = note.Techniques;
        // Each mark once, from any of the editor's names for it (TuxGuitarLosses.Written lists them; the others are reported as not written).
        if (TechniqueNames.HasPalmMute(t)) element.Add(new XElement("palmMute"));
        if (t.Contains(TechniqueNames.LetRing)) element.Add(new XElement("letRing"));
        if (t.Contains(TechniqueNames.Hopo) || t.Contains(TechniqueNames.HopoOrigin)) element.Add(new XElement("hammer"));
        if (grace is null && (t.Contains("Slide") || t.Contains(TechniqueNames.LegatoSlide) || t.Contains(TechniqueNames.ShiftSlide))) element.Add(new XElement("slide"));
        if (t.Contains(TechniqueNames.Vibrato) || t.Contains(TechniqueNames.WideVibrato)) element.Add(new XElement("vibrato"));
        if (cell.Staccato || t.Contains("Staccato")) element.Add(new XElement("staccato"));
        if (t.Contains(TechniqueNames.Tapping) || t.Contains("LeftTap")) element.Add(new XElement("tapping"));
        foreach (var tech in t)
        {
            switch (tech)
            {
                case "Pop": element.Add(new XElement("popping")); break;
                case "Slap": element.Add(new XElement("slapping")); break;
                case "FadeIn": element.Add(new XElement("fadeIn")); break;
                case "Harmonic": element.Add(new XElement("harmonic", new XAttribute("data", (int)(note.HarmonicFret ?? 12)), new XAttribute("type", "N.H"))); break;
                case "ArtificialHarmonic": element.Add(new XElement("harmonic", new XAttribute("data", (int)(note.HarmonicFret ?? 0)), new XAttribute("type", "A.H"))); break;
                case "PinchHarmonic": element.Add(new XElement("harmonic", new XAttribute("data", (int)(note.HarmonicFret ?? 0)), new XAttribute("type", "P.H"))); break;
                case "TapHarmonic": element.Add(new XElement("harmonic", new XAttribute("data", (int)(note.HarmonicFret ?? 0)), new XAttribute("type", "T.H"))); break;
                case "SemiHarmonic": element.Add(new XElement("harmonic", new XAttribute("data", (int)(note.HarmonicFret ?? 0)), new XAttribute("type", "S.H"))); break;
                case "TremoloPick": element.Add(new XElement("tremoloPicking", new XAttribute("duration", cell.TremoloPickDenominator != 0 ? cell.TremoloPickDenominator : 16))); break;
                case "Trill": element.Add(new XElement("trill", new XAttribute("duration", note.TrillDurationDenominator != 0 ? note.TrillDurationDenominator : 8), new XAttribute("fret", track.IsDrumTrack ? note.TrillTargetMidi : track.FretOf(note.StringIndex, note.TrillTargetMidi)))); break;
                case "Bend":
                    var bend = new XElement("bend");
                    foreach (var p in note.BendPoints) bend.Add(new XElement("point", new XAttribute("position", (int)Math.Round(p.Offset / 5.0)), new XAttribute("value", (int)Math.Round(p.Value))));
                    element.Add(bend);
                    break;
            }
        }
        return element;
    }

    private static bool IsContent(TabCell cell) => cell.Notes.Count > 0 || cell.IsRest || !string.IsNullOrWhiteSpace(cell.Text);
    private static string? PickOf(TabCell? cell)
    {
        if (cell is null) return null;
        if (cell.Notes.Any(n => n.Techniques.Contains("PickDown"))) return "down";
        if (cell.Notes.Any(n => n.Techniques.Contains("PickUp"))) return "up";
        return null;
    }
    private static (string Direction, int Value)? StrokeOf(TabCell? cell)
    {
        if (cell is null) return null;
        // an arpeggio is written as the stroke of its direction (TuxGuitar has no separate arpeggio)
        if (cell.Notes.Any(n => n.Techniques.Contains("BrushDown") || n.Techniques.Contains("ArpeggioDown"))) return ("down", (int)Math.Round(cell.BrushStepSlots));
        if (cell.Notes.Any(n => n.Techniques.Contains("BrushUp") || n.Techniques.Contains("ArpeggioUp"))) return ("up", (int)Math.Round(cell.BrushStepSlots));
        return null;
    }
    private static string MapClef(string clef) => clef switch
    {
        Clefs.Bass => "bass",
        Clefs.Alto => "alto",
        Clefs.Percussion => "treble",
        _ => "treble",
    };

    private static void RequireNotation(SongProject project)
    {
        foreach (var t in project.Tracks)
            if (!t.IsAudio) return;
        throw new InvalidOperationException("This song has only audio tracks, so there is no notation to write as a TuxGuitar file. Add a tab track, or save it as a native project file to keep the audio tracks.");
    }
}
