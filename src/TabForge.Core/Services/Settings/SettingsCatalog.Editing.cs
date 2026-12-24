using TabForge.Documents;
using TabForge.Models;
using TabForge.Menus;
using TabForge.Services.Bars;
using TabForge.Services.Editing;
using TabForge.Services.Sections;

namespace TabForge.Services.Settings;

// Owns: the Editing part of the settings catalogue (rows in Preferences order).
// Does not own: page layout (SettingsCatalog.Layout) or the stored values (AppSettings).
// Tests: no dedicated test class.
public static partial class SettingsCatalog
{
    private static List<SettingDescriptor> EditingRows(AppSettings s)
    {
        var a = s.Appearance!;
        var ed = s.Editing!;
        var timeline = s.Timeline!;
        return new List<SettingDescriptor>
        {
            // Editing
            Choice(Editing, "Entry", "editing.duration", "Default note value", v => ed.DefaultDuration = int.Parse(v), () => ed.DefaultDuration.ToString(),
                new[] { "1", "2", "4", "8", "16", "32", "64" }, "Duration used for newly entered notes.", "whole half quarter eighth sixteenth thirty-second value"),
            Bool(Editing, "Entry", "editing.advance", "Move to the next note after writing", v => ed.MoveToNextNoteAfterWriting = v, () => ed.MoveToNextNoteAfterWriting,
                "Off (default): the cursor stays on the note just written. On: it moves to the next beat. The arrow keys and a click always move it.", "auto advance caret move next note write"),
            Bool(Editing, "Entry", "editing.reverseplusminus", "Plus key lengthens notes", v => ed.PlusKeyLengthensNotes = v, () => ed.PlusKeyLengthensNotes,
                "Off (default): + makes the note shorter (half to quarter) and - makes it longer. On: + lengthens and - shortens.", "plus minus duration shorter longer reverse gp5"),
            Bool(Editing, "Entry", "editing.preventoverflow", "Prevent rhythms that overfill a bar", v => ed.PreventBarOverflow = v, () => ed.PreventBarOverflow,
                "Off (default): notes can be made longer freely and a bar that no longer adds up turns red. On: such changes are refused.", "red bar overfill duration longer block prevent"),
            Bool(Editing, "Entry", "editing.fillrests", "Add rests automatically to fill bars", v => ed.FillBarsWithRests = v, () => ed.FillBarsWithRests,
                "On (default): a bar you edit always adds up. Empty space becomes rests, a deleted beat becomes a rest of the same length, and a typed note takes its place inside a rest. Off: bars may stay incomplete and show red.", "rest fill complete bar incomplete red empty gap"),
            Choice(Editing, "Entry", "editing.deleteleaves", "When deleting notes, leave", v => ed.MergeRestsOnDelete = v == "Merged rests", () => ed.MergeRestsOnDelete ? "Merged rests" : "A rest of the same length",
                new[] { "A rest of the same length", "Merged rests" },
                "Used with \"Fill incomplete bars with rests\". A rest of the same length keeps the deleted note's value. Merged rests join the deleted notes and the rests beside them into the " +
                    "fewest rests that fill the bar (a cleared bar becomes one whole-bar rest).",
                "delete notes rest merge whole bar clear"),
            Bool(Editing, "Safety", "editing.confirmdelete", "Confirm before deleting a bar", v => ed.ConfirmDeleteBar = v, () => ed.ConfirmDeleteBar,
                "Ask before deleting a bar and shifting later content.", "confirm delete bar prompt", hotkey: CommandIds.Bar.Delete),
            Choice(Editing, "Safety", "editing.edittarget", "Copy, cut, delete and paste act on", v => ed.EditTarget = EditTargetRule.ToChoice(EditTargetRule.FromChoice(v)), () => EditTargetRule.ToChoice(EditTargetRule.FromChoice(ed.EditTarget)),
                EditTargetRule.Choices.ToArray(), "When the grey timeline highlight and a selection both exist: whichever you clicked last (default), always the highlight, or always the selection.", "edit target highlight selection copy cut delete paste last clicked wins grey cells"),
            Bool(Editing, "Safety", "editing.confirmhighlightclear", "Confirm before clearing highlighted bars", v => ed.ConfirmHighlightClear = v, () => ed.ConfirmHighlightClear,
                "Delete and Cut on the grey highlighted cells ask before clearing their notes (the bars stay). \"Don't ask again\" in the question turns this off; turn it on to be asked again.", "confirm clear highlighted bars cells delete cut prompt ask dont ask again grey"),
            Choice(Editing, "Safety", "editing.bardelete", "Timeline cut/delete", v => ed.BarRangeDelete = BarRangePromptText.FromChoice(v), () => BarRangePromptText.ToChoice(ed.BarRangeDelete),
                BarRangePromptText.Choices,
                "Delete on bars selected on the timeline opens a prompt: leave the bars empty (clips stay), or remove them and close the gap (clips are split and moved). Pick an answer here to " +
                    "make Delete do it directly; \"Remember my choice\" in the prompt sets this too.",
                "timeline cut delete bars prompt ask empty remove gap clips remember"),
            Choice(Editing, "Converting tracks", "editing.convertmidi", "When converting MIDI clips to a tab track", v => ed.ConvertMidiClips = v, () => ed.ConvertMidiClips is "Write as notation" or "Keep as MIDI" ? ed.ConvertMidiClips : "Ask",
                new[] { "Ask", "Write as notation", "Keep as MIDI" },
                "Convert to tab track on an audio/MIDI track that has MIDI clips: ask each time, write the notes into the bars, or keep the clips as MIDI on a second lane. \"Remember my choice\" " +
                    "in the prompt sets this too.",
                "convert audio/MIDI track instrument midi clips notation remember"),
            Bool(Editing, "Clips", "editing.trimemptybars", "Remove empty bars at the end when clips shrink", v => ed.TrimEmptyBarsAtEnd = v, () => ed.TrimEmptyBarsAtEnd,
                "After a clip is deleted, cropped or moved away, the song drops the empty bars at its end, down to the last bar that holds notation, an audio clip or a MIDI clip. Bars with " +
                    "notation, sections or markers, mix-table points or repeats are always kept.",
                "clip delete crop shrink empty bars end song length trim remove"),
            Choice(Editing, "Clips", "editing.sectionaudio", "When a moved section cuts through audio", v => ed.SectionMoveAudio = SectionAudioChoice.FromLabel(v), () => SectionAudioChoice.ToLabel(ed.SectionMoveAudio),
                SectionAudioChoice.Labels,
                "Moving a section that audio or MIDI clips start before or end after: ask each time, cut the clips at the section edges and move the inside parts with the section, or move only the " +
                    "notation and leave the clips. " +
                "Clips fully inside always move. \"Remember my choice\" in the prompt sets this too.",
                "section move drag audio clip cross split leave remember prompt ask midi take"),
            Choice(Editing, "Clips", "editing.clipoverlap", "When clips overlap on a lane", v => ed.ClipOverlap = ClipOverlapChoice.FromLabel(v), () => ClipOverlapChoice.ToLabel(ed.ClipOverlap),
                ClipOverlapChoice.Labels,
                "An edit (drag, trim, paste, duplicate, import, a MIDI take growing in the piano roll, a moved section) makes two clips overlap on the same lane: " +
                "ask each time, move the existing clip to the first free lane below (the clip you edited stays put), or keep them overlapping. \"Remember my choice\" in the prompt sets this too.",
                "clip overlap lane move existing free keep overlapping drag trim paste duplicate midi take remember prompt ask"),
            Choice(Editing, "Clips", "editing.emptylane", "Clicking an empty take lane shows", v => ed.EmptyLaneClick = EmptyLaneChoice.Normalize(v), () => EmptyLaneChoice.Normalize(ed.EmptyLaneClick),
                EmptyLaneChoice.Labels,
                "A click on empty space in a take lane under a tab track's bars: the tab (default), or the piano roll on that lane, even when it holds no MIDI take yet; the first note written " +
                    "there creates a one-bar MIDI take. " +
                "The lane's right-click menu has the same choice. Audio/MIDI tracks always open the piano roll.",
                "empty take lane click piano roll tab score show midi take"),
            Choice(Editing, "Composer", "editing.composerdrumdrop", "Composer drum samples drop to", v => ed.ComposerDrumDropLane = DrumSampleDropChoice.FromLabel(v), () => DrumSampleDropChoice.ToLabel(ed.ComposerDrumDropLane),
                DrumSampleDropChoice.Labels,
                "Dropping a drum sample from the Composer onto the timeline: ask each time, write drum notation on the tab lane, or add a MIDI clip on the MIDI lane. \"Remember my choice\" in the " +
                    "prompt sets this too.",
                "composer drum sample drop tab midi lane prompt remember pattern"),
            Choice(Editing, "Sections", "editing.sectionstretch", "When stretching a section past the next one", v => ed.SectionStretch = SectionStretchChoice.FromLabel(v), () => SectionStretchChoice.ToLabel(ed.SectionStretch),
                SectionStretchChoice.Labels,
                "Dragging a section's right edge past the start of the next section: ask each time, add empty bars on every track, repeat the section's last bars to fill the new space, add a " +
                    "repeat sign round its last bars (no new bars), or stop at the next section. " +
                "Everything after the section moves later by the bars added. \"Remember my choice\" in the prompt sets this too.",
                "stretch section drag edge extend longer bars empty repeat sign last bars next section remember prompt ask"),
            Choice(Editing, "Sections", "editing.sectionstretchback", "When stretching a section backwards", v => ed.SectionStretchBack = SectionStretchBackChoice.FromLabel(v), () => SectionStretchBackChoice.ToLabel(ed.SectionStretchBack),
                SectionStretchBackChoice.Labels,
                "Dragging a section's left edge past the previous section: ask each time, add empty bars at its start on every track, repeat its first bars as a lead-in, take the previous " +
                    "section's last bars (no new bars), or stop at the previous section. " +
                "The section and everything after move later by the bars added. \"Remember my choice\" in the prompt sets this too.",
                "stretch section backwards drag left edge start earlier lead-in empty repeat first bars take previous section remember prompt ask"),
            Int(Editing, "Navigation", "editing.scorewheel", "Mouse-wheel scroll distance", v => ed.ScoreWheelScrollPixels = v, () => ed.ScoreWheelScrollPixels, SettingRanges.ScoreWheelScrollPixelsMin, SettingRanges.ScoreWheelScrollPixelsMax,
                "How far the score moves for each step of the mouse wheel (in pixels; higher = faster).", "score wheel page mouse wheel scroll pixels", "px"),

            // Copy and paste: one row per paste question that is still asked (Q2..Q6); beats onto notes always insert in the bar (Paste special offers the rest).
            PasteRow(ed, PasteQuestion.Octave, "Pastes between instruments of different range, such as guitar and bass: keep the exact pitch, or shift by an octave automatically.",
                "paste copy octave pitch range guitar bass shift instrument"),
            PasteRow(ed, PasteQuestion.BarsOntoNotes, "Pastes of whole bars onto bars that already have notes: overwrite them, or insert before or after.",
                "paste copy bars overwrite insert before after replace"),
            PasteRow(ed, PasteQuestion.BarSettings, "Whether pasted bars bring their time signature, key, tempo and similar settings, or keep the target bars' own.",
                "paste copy bar settings time signature key tempo keep target"),
            PasteRow(ed, PasteQuestion.Drums, "Pastes between a pitched instrument and a drum track: put the rhythm onto one drum sound, or do not paste.",
                "paste copy drums drum sound rhythm pitched track"),
            PasteRow(ed, PasteQuestion.MixMarks, "Whether pasted notes bring the Mix Table marks (instrument, volume, pan and effects) that were on the copied beats, or leave them out.",
                "paste copy mix table marks instrument program volume pan effects automation"),

            Bool(Editing, "Piano roll", "editing.pianoroll.needle", "Playback needle", v => ed.PianoRollPlaybackNeedle = v, () => ed.PianoRollPlaybackNeedle,
                "On (default): a thin green line runs down the piano roll from the playback marker in the ruler, through the notes and the velocity lane, and follows playback. Off: only the marker in the ruler shows. The piano roll's right-click menu has the same switch.",
                "needle playback playhead line cursor marker piano roll midi green"),
        };
    }
}
