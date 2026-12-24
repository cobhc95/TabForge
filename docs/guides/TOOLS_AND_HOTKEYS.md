# TabForge icons, commands and hotkeys

Generated from the source (the palette rows in `TabForge.Core/Presenters/PaletteToolCatalog.cs`, the palette command handling in `TabForge.Avalonia/MainWindow/Tools/MainWindowPaletteTools.cs`, and `Services/Hotkeys/HotkeyCatalog.cs`). Almost every item here can be bound to a key in **Settings → Shortcuts** (one palette icon, Change accidental, is not yet bindable); palette icons are registered automatically as `Tool.<id>` commands, so new icons become mappable without editing this list.

*Verified 2026-10-19: 520 lines (generated; see header).*

## Tools palette

| Group | Icon | Function | Command id | Hotkey command |
|---|---|---|---|---|
| Edit | `Edit/select_pointer` | Selection cursor | `edit:pointer` | Tool.edit:pointer |
| Edit | `Edit/erase_note` | Erase note | `edit:erase_note` | Tool.edit:erase_note |
| Edit | `Edit/change_accidental` | Change accidental (not yet supported) | `edit:change_accidental` | — (not bindable until supported) |
| Composition | `Composition/time_signature` | Time signature | `composition:time_signature` | existing command (see below) |
| Composition | `Composition/tempo` | Tempo change | `composition:tempo` | Tool.composition:tempo |
| Composition | `Composition/repeat_open` | Repeat start | `composition:repeat_open` | existing command (see below) |
| Composition | `Composition/repeat_close` | Repeat end / count | `composition:repeat_close` | existing command (see below) |
| Composition | `Composition/alternate_ending` | Alternate ending | `composition:alternate_ending` | Tool.composition:alternate_ending |
| Duration | `Duration/whole_note` | Whole note | `duration:whole` | Tool.duration:whole |
| Duration | `Duration/half_note` | Half note | `duration:half` | Tool.duration:half |
| Duration | `Duration/quarter_note` | Quarter note | `duration:quarter` | Tool.duration:quarter |
| Duration | `Duration/eighth_note` | Eighth note | `duration:eighth` | Tool.duration:eighth |
| Duration | `Duration/sixteenth_note` | 16th note | `duration:sixteenth` | Tool.duration:sixteenth |
| Duration | `Duration/thirty_second_note` | 32nd note | `duration:thirtysecond` | Tool.duration:thirtysecond |
| Duration | `Duration/sixty_fourth_note` | 64th note | `duration:sixtyfourth` | Tool.duration:sixtyfourth |
| Duration | `Duration/dotted_note` | Dotted duration | `duration:dotted` | existing command (see below) |
| Duration | `Duration/double_dotted_note` | Double-dotted duration | `duration:double-dotted` | existing command (see below) |
| Duration | `Duration/tied_note` | Tie | `duration:tie` | existing command (see below) |
| Duration | `Duration/tuplet` | Triplet | `duration:tuplet` | existing command (see below) |
| Duration | `Duration/tuplet_menu` | Choose tuplet ratio | `duration:tuplet-menu` | Tool.duration:tuplet-menu |
| Dynamic | `Dynamic/ppp` | ppp | `dynamic:ppp` | Tool.dynamic:ppp |
| Dynamic | `Dynamic/pp` | pp | `dynamic:pp` | Tool.dynamic:pp |
| Dynamic | `Dynamic/p` | p | `dynamic:p` | Tool.dynamic:p |
| Dynamic | `Dynamic/mp` | mp | `dynamic:mp` | Tool.dynamic:mp |
| Dynamic | `Dynamic/mf` | mf | `dynamic:mf` | Tool.dynamic:mf |
| Dynamic | `Dynamic/f` | f | `dynamic:f` | Tool.dynamic:f |
| Dynamic | `Dynamic/ff` | ff | `dynamic:ff` | Tool.dynamic:ff |
| Dynamic | `Dynamic/fff` | fff | `dynamic:fff` | Tool.dynamic:fff |
| Effects | `Effects/vibrato` | Vibrato | `effect:vibrato` | existing command (see below) |
| Effects | `Effects/bend` | Bend (opens the bend editor) | `effect:bend` | existing command (see below) |
| Effects | `Effects/tremolo_bar` | Tremolo bar (opens the tremolo bar editor) | `effect:tremolo_bar` | existing command (see below) |
| Effects | `Effects/slides` | Slide | `effect:slides` | existing command (see below) |
| Effects | `Effects/dead_note` | Dead note | `effect:dead_note` | existing command (see below) |
| Effects | `Effects/hammer_on_pull_off` | Hammer-on / pull-off | `effect:hammer_on_pull_off` | existing command (see below) |
| Effects | `Effects/ghost_note` | Ghost note | `effect:ghost_note` | existing command (see below) |
| Effects | `Effects/accent` | Accent | `effect:accent` | Tool.effect:accent |
| Effects | `Effects/heavy_accent` | Heavy accent | `effect:heavy_accent` | Tool.effect:heavy_accent |
| Effects | `Effects/let_ring` | Let ring | `effect:let_ring` | existing command (see below) |
| Effects | `Effects/natural_harmonic` | Natural harmonic | `effect:natural_harmonic` | existing command (see below) |
| Effects | `Effects/grace_note` | Grace note | `effect:grace_note` | existing command (see below) |
| Effects | `Effects/trill` | Trill | `effect:trill` | existing command (see below) |
| Effects | `Effects/tremolo_picking` | Tremolo picking | `effect:tremolo_picking` | Tool.effect:tremolo_picking |
| Effects | `Effects/palm_mute` | Palm mute | `effect:palm_mute` | existing command (see below) |
| Effects | `Effects/staccato` | Staccato | `effect:staccato` | existing command (see below) |
| Effects | `Effects/tapping` | Tapping | `effect:tapping` | Tool.effect:tapping |
| Effects | `Effects/slapping` | Slapping | `effect:slapping` | Tool.effect:slapping |
| Effects | `Effects/popping` | Popping | `effect:popping` | Tool.effect:popping |
| Effects | `Effects/fade_in` | Fade in | `effect:fade_in` | existing command (see below) |
| Beat | `Beat/chord` | Chord | `effect:chord` | existing command (see below) |
| Beat | `Beat/chord_menu` | Choose chord | `effect:chord_menu` | Tool.effect:chord_menu |
| Beat | `Beat/text` | Text annotation | `effect:text` | existing command (see below) |
| Beat | `Beat/stroke_down` | Brush down | `effect:stroke_down` | Tool.effect:stroke_down |
| Beat | `Beat/stroke_up` | Brush up | `effect:stroke_up` | Tool.effect:stroke_up |
| Beat | `Beat/pickstroke_down` | Pickstroke down | `effect:pickstroke_down` | Tool.effect:pickstroke_down |
| Beat | `Beat/pickstroke_up` | Pickstroke up | `effect:pickstroke_up` | Tool.effect:pickstroke_up |

## Structure palette

| Group | Icon | Function | Command id | Hotkey command |
|---|---|---|---|---|
| Bar editing | `More/insert_bar` | Insert bar before the cursor | `gp:insert_bar` | existing command (see below) |
| Bar editing | `More/append_bar` | Add bar at the end | `gp:append_bar` | Tool.gp:append_bar |
| Bar editing | `More/duplicate_bar` | Duplicate bar | `gp:duplicate_bar` | Tool.gp:duplicate_bar |
| Bar editing | `More/delete_bar` | Delete bar | `gp:delete_bar` | existing command (see below) |
| Bar editing | `More/check_bar` | Check bar durations | `gp:check_bars` | existing command (see below) |
| Step through | `More/step_back` | Step back one beat | `gp:step_back` | Tool.gp:step_back |
| Step through | `More/step_forward` | Step forward one beat | `gp:step_forward` | Tool.gp:step_forward |
| Bars | `Composition/time_signature` | Time signature | `composition:time_signature` | existing command (see below) |
| Bars | `Composition/tempo` | Tempo change | `composition:tempo` | Tool.composition:tempo |
| Bars | `Composition/repeat_open` | Repeat start | `composition:repeat_open` | existing command (see below) |
| Bars | `Composition/repeat_close` | Repeat end / count | `composition:repeat_close` | existing command (see below) |
| Key and bars | `More/key_signature` | Key signature | `gp:key_signature` | existing command (see below) |
| Key and bars | `More/triplet_feel` | Triplet feel | `gp:triplet_feel` | Tool.gp:triplet_feel |
| Key and bars | `More/free_time` | Free time | `gp:free_time` | Tool.gp:free_time |
| Key and bars | `More/double_barline` | Double barline | `gp:double_barline` | Tool.gp:double_barline |
| Repeats and directions | `More/repeat_one_bar` | One-bar repeat | `gp:repeat_one_bar` | Tool.gp:repeat_one_bar |
| Repeats and directions | `More/repeat_two_bars` | Two-bar repeat | `gp:repeat_two_bars` | Tool.gp:repeat_two_bars |
| Repeats and directions | `More/directions` | Score directions | `gp:directions` | existing command (see below) |
| Markers | `More/add_marker` | Add marker | `gp:add_marker` | Tool.gp:add_marker |
| Markers | `More/marker_list` | Marker list | `gp:marker_list` | Tool.gp:marker_list |
| Markers | `More/previous_marker` | Previous marker | `gp:previous_marker` | existing command (see below) |
| Markers | `More/next_marker` | Next marker | `gp:next_marker` | existing command (see below) |

## Rhythm palette

| Group | Icon | Function | Command id | Hotkey command |
|---|---|---|---|---|
| Tuplets and ties | `More/custom_ntuplet` | N-tuplet | `gp:custom_ntuplet` | Tool.gp:custom_ntuplet |
| Tuplets and ties | `More/tie_note` | Tie note | `gp:tie_note` | Tool.gp:tie_note |
| Tuplets and ties | `More/tie_beat` | Tie beat / chord | `gp:tie_beat` | Tool.gp:tie_beat |
| Sounding pitch and duration | `More/sound_duration` | Sound duration | `gp:sound_duration` | Tool.gp:sound_duration |
| Sounding pitch and duration | `More/octave_8va` | 8va — octave above | `gp:octave_8va` | Tool.gp:octave_8va |
| Sounding pitch and duration | `More/octave_8vb` | 8vb — octave below | `gp:octave_8vb` | Tool.gp:octave_8vb |
| Sounding pitch and duration | `More/octave_15ma` | 15ma — two octaves above | `gp:octave_15ma` | Tool.gp:octave_15ma |
| Sounding pitch and duration | `More/octave_15mb` | 15mb — two octaves below | `gp:octave_15mb` | Tool.gp:octave_15mb |

## Layout palette

| Group | Icon | Function | Command id | Hotkey command |
|---|---|---|---|---|
| Voices | `More/voice_lead` | Voice 1 | `gp:voice_1` | Tool.gp:voice_1 |
| Voices | `More/voice_bass` | Voice 2 | `gp:voice_2` | Tool.gp:voice_2 |
| Voices | `More/inactive_voice_gray` | Gray inactive voice | `gp:inactive_voice_gray` | Tool.gp:inactive_voice_gray |
| System layout | `More/force_line_break` | Force line break | `gp:force_line_break` | Tool.gp:force_line_break |
| System layout | `More/prevent_line_break` | Prevent line break | `gp:prevent_line_break` | Tool.gp:prevent_line_break |
| Beaming | `More/beam_auto` | Automatic beaming | `gp:beam_auto` | Tool.gp:beam_auto |
| Beaming | `More/beam_force` | Force beam group | `gp:beam_force` | Tool.gp:beam_force |
| Beaming | `More/beam_break` | Break primary beam | `gp:beam_break` | Tool.gp:beam_break |
| Beaming | `More/beam_break_secondary` | Break secondary beam | `gp:beam_break_secondary` | Tool.gp:beam_break_secondary |
| Stems | `More/stem_auto` | Automatic stem direction | `gp:stem_auto` | Tool.gp:stem_auto |
| Stems | `More/stem_invert` | Invert stem direction | `gp:stem_invert` | Tool.gp:stem_invert |

## Commands (Settings → Shortcuts)

Default keys are the **TabForge** preset, identical to the **Classic** preset except that the two Add track keys swap places (see that row). The **Alternative** column holds keys only: it shows where that preset differs (blank = same as TabForge, "—" = unbound). Menu paths and notes are in the *What it does* column.

| Category | Command | What it does | Id | TabForge / Classic | Alternative |
|---|---|---|---|---|---|
| File and tabs | New score | Create a new score in a new tab. | `File.New` | Ctrl+N |  |
| File and tabs | New from template | Create a new score from a built-in or saved template (File > New from template). (Also File > New from template.) | `File.NewFromTemplate` | — |  |
| File and tabs | Save as template | Save a copy of the active score as a template in the templates folder. (Templates are stored in %APPDATA%\TabForge\Templates.) | `File.SaveAsTemplate` | — |  |
| File and tabs | Open score | Open a .tforge or score file in the current tab. | `File.Open` | Ctrl+O |  |
| File and tabs | Open score in new tab | Open a .tforge or score file in a new tab. | `File.OpenInNewTab` | Ctrl+Shift+O |  |
| File and tabs | Import PDF or picture | Read a PDF or a picture (PNG, JPEG, GIF, SVG) of tab, notation or both into a new song; the bars it could not read for certain are listed after the import. (Also File > Import > PDF or picture.) | `File.ImportPdf` | — |  |
| File and tabs | Save | Save the active score. | `File.Save` | Ctrl+S |  |
| File and tabs | Save as | Save the active score under a new name. | `File.SaveAs` | Ctrl+Shift+S | F12 |
| File and tabs | Cancel import | Cancel the score import(s) running in the background (same as the status-bar Cancel button). (Unbound by default; Esc is used by other commands.) | `File.CancelImport` | — |  |
| File and tabs | Export PDF | Export the engraved score (notation and tab) as a PDF file. (Also File > Export PDF.) | `File.ExportPdf` | — |  |
| File and tabs | Export MusicXML | Export the song as uncompressed MusicXML (.musicxml): a part per track with notation and a tab staff. (Also File > Export MusicXML.) | `File.ExportMusicXml` | — |  |
| File and tabs | Export video (MP4) | Export the song as an MP4 video of the score, its instrument and the Band view, with the full audio mix, in 1080p or 4K at 30, 60 or 120 frames per second. (Also File > Export video.) | `File.ExportVideo` | — |  |
| File and tabs | Export MIDI | Export the song as a standard MIDI file (File > Export MIDI). (Also File > Export MIDI.) | `File.ExportMidi` | — |  |
| File and tabs | Export ASCII tab | Export the tablature as a plain-text ASCII tab file (File > Export ASCII tab). (Also File > Export ASCII tab.) | `File.ExportAscii` | — |  |
| File and tabs | Export compatible .gp file | Write a compatible .gp copy for other programs. If the song uses something that file cannot hold, you choose first: keep a full TabForge copy, export the compatible file only, or cancel. (Also File > Export compatible .gp file.) | `File.ExportGuitarPro` | — |  |
| File and tabs | Export .gp5 file (older programs) | Write a .gp5 copy for older programs. If the format cannot hold something in the song, you see what is changed or left out first, then choose Save copy or Cancel. The song stays on its own file. (Also File > Export > .gp5 file, and the .gp5 type in Save As.) | `File.ExportGp5` | — |  |
| File and tabs | Export .gp4 file (older programs) | Write a .gp4 copy for older programs. If the format cannot hold something in the song, you see what is changed or left out first, then choose Save copy or Cancel. The song stays on its own file. (Also File > Export > .gp4 file, and the .gp4 type in Save As.) | `File.ExportGp4` | — |  |
| File and tabs | Export .gp3 file (older programs) | Write a .gp3 copy for older programs. If the format cannot hold something in the song, you see what is changed or left out first, then choose Save copy or Cancel. The song stays on its own file. (Also File > Export > .gp3 file, and the .gp3 type in Save As.) | `File.ExportGp3` | — |  |
| File and tabs | Project settings | Open the project settings: song info, credits, tempo and key (the toolbar's Project settings button). (Also the toolbar's Project settings button.) | `File.ProjectSettings` | — |  |
| File and tabs | Command palette | Search every command by name, see its key and run it. (Also Help > Command palette.) | `App.CommandPalette` | Ctrl+Shift+A |  |
| File and tabs | Render to audio file | Render the song to WAV / MP3 (master mix and / or stems) faster than realtime. (Also File > Export > Audio file.) | `File.Render` | Ctrl+Alt+R |  |
| File and tabs | Print | Print the active score (not available yet: the File menu row is disabled). | `File.Print` | Ctrl+P |  |
| File and tabs | Print preview | Preview the printed page (not available yet: the File menu row is disabled). | `File.PrintPreview` | Ctrl+Shift+P |  |
| File and tabs | Close tab | Close the active tab. | `Tab.Close` | Ctrl+W |  |
| File and tabs | Duplicate tab | Duplicate the active tab as an unsaved copy. | `Tab.Duplicate` | Ctrl+Shift+D | — |
| File and tabs | Preferences | Open this settings window. | `App.Preferences` | Ctrl+OemComma | F7 |
| Editing | Undo | Undo the last edit. | `Edit.Undo` | Ctrl+Z |  |
| Editing | Redo | Redo the last undone edit. | `Edit.Redo` | Ctrl+Y |  |
| Editing | Copy | Copy the selected beats or bars, or the beat at the cursor. | `Edit.Copy` | Ctrl+C |  |
| Editing | Cut | Cut the selected beats or bars (later beats move up; whole bars are removed, or emptied on one track of several). | `Edit.Cut` | Ctrl+X |  |
| Editing | Paste | Paste at the cursor, or over the selected beats (asks to overwrite the selection, the whole bar, or insert); notes that do not fit stay in the bar, which shows red. | `Edit.Paste` | Ctrl+V |  |
| Editing | Paste special | Paste with a repeat count, replace or insert, octave shift, keep string and fret, and bar settings. | `Edit.PasteSpecial` | Ctrl+Shift+V | — |
| Editing | Select whole track | Select every bar of the track. | `Edit.SelectAll` | Ctrl+A |  |
| Editing | Insert beat | Insert an empty beat at the cursor and push the rest of the bar right (the bar keeps its length). | `Edit.InsertBeat` | Insert |  |
| Editing | Delete beats (shift left) | Remove the beat at the cursor and pull the rest of the bar left. Remove the beat at the cursor and pull the rest of the bar left. The Delete key clears the notes first, and removes an empty beat the same way. (Also Edit > Delete beats.) | `Edit.DeleteBeats` | — |  |
| Editing | Repeat selection | Repeat the selected bars. (Was Ctrl+R; Ctrl+R now records.) | `Edit.RepeatSelection` | Ctrl+Shift+R |  |
| Transport | Play / pause | Start or pause playback. | `Transport.PlayPause` | Space |  |
| Transport | Play from the start | Restart playback from the beginning. | `Transport.PlayFromStart` | Shift+Space |  |
| Transport | Stop | Stop playback and return to the edit cursor. | `Transport.Stop` | Ctrl+OemPeriod |  |
| Transport | Loop | Play the loop range repeatedly. | `Transport.Loop` | F9 | F9 |
| Transport | Metronome on / off | Turn the metronome click on or off (the same as the transport's Metronome button). (No menu row: use the transport Metronome button or the command palette.) | `Transport.Metronome` | — |  |
| Transport | Panic (all notes off) | Silence every stuck note and the sustain pedal on all outputs, also while stopped (the same as Tools > Panic). | `Transport.Panic` | — |  |
| Transport | Count-in on / off | Turn the count-in before playback on or off (the same as the transport's Count-in button). (No menu row: use the transport Count-in button or the command palette.) | `Transport.CountIn` | — |  |
| Bars and sections | Insert bar | Insert an empty bar before the cursor. | `Bar.Insert` | Ctrl+Insert |  |
| Bars and sections | Delete bar | Delete the bar at the cursor. | `Bar.Delete` | Ctrl+Delete |  |
| Bars and sections | Mix table | Change instrument, volume, pan, effects or tempo from the selected beat. | `Beat.MixTable` | F10 |  |
| Bars and sections | Add section | Add a new section (marker) at the cursor bar. | `Section.Add` | M |  |
| Bars and sections | Time signature | Change the time signature. | `Bar.TimeSignature` | Ctrl+Shift+T |  |
| Bars and sections | Key signature | Change the key signature. | `Bar.KeySignature` | Ctrl+K |  |
| Bars and sections | Clef | Change the clef of the track. | `Bar.Clef` | K |  |
| Bars and sections | Directions | Edit repeat/DC/DS directions. | `Bar.Directions` | D |  |
| Bars and sections | Go to bar | Jump to a bar number. | `Bar.GoTo` | Ctrl+G |  |
| Bars and sections | Read current bar | Announce every beat of the current bar (for screen readers; also shown in the status bar). | `Reader.ReadBar` | Ctrl+Alt+B |  |
| Bars and sections | Read position | Announce the track, bar, beat, string, section, time signature, tempo and time of the cursor (for screen readers; also shown in the status bar). | `Reader.ReadPosition` | Ctrl+Alt+P |  |
| Bars and sections | First bar | Jump to the first bar. | `Bar.First` | Ctrl+Home | Ctrl+Shift+Left |
| Bars and sections | Last bar | Jump to the last written beat of the last bar. | `Bar.Last` | Ctrl+End | Ctrl+Shift+Right |
| Bars and sections | Check bars | Report bars that do not fill their time signature. | `Bar.Check` | F4 |  |
| Bars and sections | Score information | Edit title, artist and other score information. | `Bar.ScoreInfo` | F5 |  |
| Bars and sections | Section editor | Add or edit a section marker. | `Section.Edit` | Shift+Insert |  |
| Bars and sections | Previous section | Jump to the previous section. | `Section.Previous` | Alt+Shift+Left | Alt+Left |
| Bars and sections | Next section | Jump to the next section. | `Section.Next` | Alt+Shift+Right | Alt+Right |
| Notes and tracks | Chord name | Attach a chord name to the beat. | `Note.Chord` | A |  |
| Notes and tracks | Beat text | Attach text to the beat. | `Note.Text` | T |  |
| Notes and tracks | Add track | Open the Add track window. | `Track.Add` | Ctrl+T (Hotkey 1), Ctrl+Shift+Insert (Hotkey 2) | The Classic preset swaps them: Ctrl+Shift+Insert is Hotkey 1. Menus and tooltips show whichever keys are set. |
| Notes and tracks | Delete track | Delete the selected track. | `Track.Delete` | Ctrl+Shift+Delete |  |
| Notes and tracks | Track properties | Edit the selected track's properties. | `Track.Properties` | F6 |  |
| Transport | Speed up | Playback speed to the next preset (50, 75, 100, 125, 150, 200 %). | `Playback.SpeedUp` | Ctrl+Alt+Up |  |
| Transport | Slow down | Playback speed to the previous preset (50, 75, 100, 125, 150, 200 %). | `Playback.SpeedDown` | Ctrl+Alt+Down |  |
| Transport | Reset speed to 100 % | Play at the song's own tempo (100 %). | `Playback.SpeedReset` | Ctrl+Alt+D0 |  |
| Notes and tracks | Move track up | Move the selected track up one place in the track list. In the Mixer window it moves the selected mixer row (a track, or a whole group) up; a track passing the top of its group joins the group above. | `Track.MoveUp` | Alt+Shift+Up |  |
| Notes and tracks | Move track down | Move the selected track down one place in the track list. In the Mixer window it moves the selected mixer row (a track, or a whole group) down; a track passing the end of its group joins the group below. | `Track.MoveDown` | Alt+Shift+Down |  |
| Notes and tracks | Transpose | Transpose the notes of the selected track (or only the selected bars) by a number of semitones, in every voice. Drum tracks are skipped. One undo step. | `Tools.Transpose` | — |  |
| Notes and tracks | Convert track to audio/MIDI track | Turn the selected tab track into an audio/MIDI track; its notation becomes a MIDI clip. | `Track.ConvertToAudio` | — | No default key. |
| Notes and tracks | Next track | Select the next track. | `Track.Next` | Ctrl+Shift+Down |  |
| Notes and tracks | Previous track | Select the previous track. | `Track.Previous` | Ctrl+Shift+Up |  |
| View | Show track list | Scroll the track list (the mixer table with every track) into view; click a track's colour block there to jump to it. | `View.Multitrack` | F3 |  |
| View | Show / hide arrangement overview | Show or hide the Arrangement (timeline) panel, the same as View > Arrangement overview. | `View.Global` | F8 |  |
| View | Fullscreen | Toggle fullscreen. | `View.Fullscreen` | F11 |  |
| View | Zoom in | Increase the score zoom. | `View.ZoomIn` | Ctrl+OemPlus | Ctrl+Add (numpad +) |
| View | Zoom out | Decrease the score zoom. | `View.ZoomOut` | Ctrl+OemMinus | Ctrl+Subtract (numpad -) |
| Notes and tracks | Repeat previous beat | Copy the previous beat onto the cursor. | `Note.RepeatBeat` | C | — |
| Durations | Longer note value | Make the note value one step longer (16th to 8th to quarter...). By default the - key and numpad - lengthen; Preferences > Editing > "Plus key lengthens notes" swaps the + and - keys. | `Note.Longer` | OemMinus (the - key) |  |
| Durations | Shorter note value | Make the note value one step shorter (quarter to 8th to 16th...). By default the + key, Shift+= and numpad + shorten; Preferences > Editing > "Plus key lengthens notes" swaps the + and - keys. | `Note.Shorter` | OemPlus (the + / = key) |  |
| Notes and tracks | Shift pitch up (semitone) | Raise the selected note by a semitone. | `Note.PitchUp` | Shift+Up |  |
| Notes and tracks | Shift pitch down (semitone) | Lower the selected note by a semitone. | `Note.PitchDown` | Shift+Down |  |
| Notes and tracks | Move note to higher string | Move the selected note(s) to the next higher string, keeping the pitch (the fret is recalculated). Nothing changes when the pitch cannot be played there or the string is taken in that beat. On an empty spot the cursor moves to the higher string. The plain Up arrow moves only the cursor. | `Note.MoveStringUp` | Alt+Up |  |
| Notes and tracks | Move note to lower string | Move the selected note(s) to the next lower string, keeping the pitch (the fret is recalculated). Nothing changes when the pitch cannot be played there or the string is taken in that beat. On an empty spot the cursor moves to the lower string. The plain Down arrow moves only the cursor. | `Note.MoveStringDown` | Alt+Down |  |
| Notes and tracks | Rest | Turn the beat into a rest (or back). | `Note.Rest` | R |  |
| Notes and tracks | Tie note | Tie the note to the previous one. | `Note.Tie` | L |  |
| Notes and tracks | Fermata | Hold the beat. | `Note.Fermata` | F | — |
| Note effects | Accent | Toggle an accent on the beat or selection (same as the Accent tool). | `Note.Accent` | Oem1 |  |
| Note effects | Staccato | Play the note short. | `Note.Staccato` | Shift+D1 |  |
| Note effects | Tenuto | Hold the note for its full value. | `Note.Tenuto` | Shift+OemMinus |  |
| Note effects | Bend | Open the bend editor (same as the Bend tool). | `Note.Bend` | B |  |
| Note effects | Bend editor | Open the bend editor: draw the bend curve or pick a preset. | `Note.BendEditor` |  |  |
| Note effects | Hammer-on / pull-off | Legato to the next note. | `Note.HammerPull` | H |  |
| Note effects | Vibrato | Left-hand vibrato. | `Note.Vibrato` | V |  |
| Note effects | Legato slide | Slide into the next note. | `Note.Slide` | S |  |
| Note effects | Let ring | Let the note ring over. | `Note.LetRing` | I |  |
| Note effects | Dead note | Muted, percussive note. | `Note.Dead` | X |  |
| Note effects | Ghost note | Very soft note in brackets. | `Note.Ghost` | O |  |
| Note effects | Natural harmonic | Open the harmonic editor (same as the Harmonic tool); on a note that has a harmonic, remove it. | `Note.Harmonic` | Y |  |
| Note effects | Trill | Open the trill editor (same as the Trill tool). | `Note.Trill` | N |  |
| Note effects | Tremolo bar | Open the tremolo bar editor (same as the Tremolo bar tool). | `Note.TremoloBar` | W |  |
| Note effects | Tremolo bar editor | Open the tremolo bar editor: draw the whammy curve or pick a preset. | `Note.TremoloBarEditor` |  |  |
| Note effects | Grace note | Open the grace note editor (same as the Grace tool). | `Note.Grace` | G |  |
| Note effects | Trill editor | Open the trill editor: set the trill fret and speed or pick a preset. | `Note.TrillEditor` |  |  |
| Note effects | Grace note editor | Open the grace note editor: fret, position, duration, dynamic and transition. | `Note.GraceEditor` |  |  |
| Note effects | Harmonic editor | Open the harmonic editor: pick the harmonic type and its fret. | `Note.HarmonicEditor` |  |  |
| Note effects | Palm mute | Palm-muted note. | `Note.PalmMute` | P |  |
| Note effects | Fade in | Volume swell in. | `Note.FadeIn` | Shift+OemComma | F |
| Note effects | Fade out | Volume swell out. | `Note.FadeOut` | Shift+OemPeriod |  |
| Durations | Dotted | Add or remove a dot. | `Note.Dot` | OemPeriod (Hotkey 1), Decimal = numpad . (Hotkey 2) | Multiply |
| Durations | Double dotted | Make the beat double-dotted. | `Note.DoubleDot` | — |  |
| Durations | Triplet | Toggle triplet (numpad / also works). | `Note.Triplet` | OemQuestion |  |
| Bars and sections | Repeat start | Start a repeated passage. | `Bar.RepeatOpen` | OemOpenBrackets |  |
| Bars and sections | Repeat end | End a repeated passage. | `Bar.RepeatClose` | OemCloseBrackets |  |
| View | Switch instrument view | Cycle the instrument panel between fretboard, keyboard and drum pads (this session; the default is in Settings > Fretboard & Keyboard). | `View.InstrumentView` | — |  |
| View | Show / hide side panel | Hide the side panel (tools, sections, practice) for more score space, or bring it back. | `View.SidePanel` | — |  |
| View | Show / hide fretboard / keyboard | Hide the instrument panel (fretboard, keyboard or drum map) for more score space, or bring it back (same as View > Instrument view). (Also the fretboard button next to the side-panel button in the toolbar.) | `View.InstrumentPanel` | — |  |
| View | Show / hide Band view | Switch to the Band layout (every track's instrument and tab in rows, with the arrangement below), or back to the layout you left (same as View > Band view). | `View.BandView` | Ctrl+Shift+B |  |
| View | Show / hide Keyboard mode (experimental) | Show or hide the Keyboard mode pane: the notes of the selected track fall onto a key strip in time with playback (same as View > Keyboard mode (experimental)). | `View.LearnMode` | Ctrl+Alt+L | Plus and minus (or Ctrl + wheel) change the look-ahead while the pane has focus; the pane's control bar has play, speed, wait, loop, hands, look-ahead, note names, fingers and the MIDI input. |
| View | Keyboard mode: wait for the right notes | Turn on or off the pause at each chord in Keyboard mode until its notes are pressed (the Preferences setting of the same name). | `Learn.ToggleWait` | Ctrl+Alt+W |  |
| View | Keyboard mode: skip the awaited chord | Give up the chord the song is waiting for (a miss) and carry on. | `Learn.WaitSkip` | Ctrl+Alt+Q |  |
| View | Keyboard mode: more seconds ahead (shorter notes) | Show one more second of notes above the keys in Keyboard mode: the notes get shorter and you see further ahead (the + of its control bar). (Also plus over the view, or Ctrl + mouse wheel down.) | `Learn.LookAheadLonger` | Ctrl+Alt+OemPlus |  |
| View | Keyboard mode: fewer seconds ahead (longer notes) | Show one second fewer of notes above the keys in Keyboard mode: the notes get longer and easier to read (the - of its control bar). (Also minus over the view, or Ctrl + mouse wheel up.) | `Learn.LookAheadShorter` | Ctrl+Alt+OemMinus |  |
| View | Keyboard mode: view in its own window | Open the falling-notes view in its own window, or bring it back (Keyboard mode on; F11 in the window toggles full screen, Esc leaves it: control gestures, not in Shortcuts). | `View.LearnPopout` | Ctrl+Alt+O |  |
| View | Compact mode | Hide every track row and show the master track lane at twice its height, so the score and the other panes get the room; again brings the tracks back (same as View > Compact mode). | `View.CompactMode` | Ctrl+Alt+C |  |
| View | Band view: show / hide the selected track's row | Add the selected track's row to the Band view, or take it out (the same as clicking its pill at the top of the Band view). | `Band.ToggleTrackRow` | — |  |
| View | Band view: more rows per screen | Show one more Band view row on the screen at once (1 to 5, 3 by default); further rows scroll. | `Band.RowsMore` | — |  |
| View | Band view: fewer rows per screen | Show one fewer Band view row on the screen at once (1 to 5, 3 by default), so each row is taller. | `Band.RowsFewer` | — |  |
| View | Band view: lane content (Tab / Notation / Both) | Switch what the Band view lanes show: the tab, the notation, or both. | `Band.CycleLaneContent` | — |  |
| View | Band view: lane layout (Vertical / Horizontal) | Switch the Band view lanes between lines stacked down the lane (vertical) and one line that slides sideways (horizontal). | `Band.CycleLaneLayout` | — |  |
| View | Band view: instrument size | Switch the Band view instruments between the full neck (or keyboard), the first 12 frets, and a small keyboard. | `Band.CycleInstrumentSize` | — |  |
| View | Band view: smooth / page follow | Switch the Band view lanes between following like the score (its Follow settings) and the Band view own smooth or page-by-page follow. | `Band.ToggleSmoothFollow` | — |  |
| View | Band view: reset row heights | Give every Band view row the shared height again (undoes rows resized one by one). | `Band.ResetRowHeights` | — |  |
| View | Band view: switch fretboard beside / above tab | Switch every Band view row between the instrument beside its tab and the instrument above its tab at the full row width. (Also the roll-down button after the Band view caption.) | `Band.ToggleFretboardAbove` | — |  |
| View | Band view: track colour frame | Show or hide the rounded frame and dim glow in the track's colour around every Band view row. (Also the roll-down button after the Band view caption.) | `Band.ToggleColourFrame` | — |  |
| View | Fretboard position: toggle top / bottom | Move the fretboard / keyboard pane between above the score (default) and below it, above the timeline (same as the fretboard's right-click menu > Position). (Also in Settings > Fretboard & Keyboard.) | `View.FretboardPosition` | — |  |
| View | Lock fretboard size | Lock or unlock the fretboard / keyboard pane's height. Unlocked, dragging its edge resizes it and the drawing scales to fit; locked, it keeps its size. (Also in the fretboard's right-click menu; unlocked by default.) | `View.LockInstrumentSize` | — |  |
| Transport | Record | Record every armed track while the song plays; press again to stop. | `Transport.Record` | Ctrl+R |  |
| Transport | Live input | Hear your instrument (the chosen audio input) through the live FX chain and the master, without a track and without recording; again turns it off. One for the whole program: it stays on across tabs and windows. | `Transport.LiveInput` | — |  |
| Transport | Record video | Record the screen and the sound to an MP4 (Settings > General > Video recording: resolution, frame rate, what to record, folder); press again to finish. Starting, stopping or a capture error never starts or stops playback. (Also File > Record video.) | `Transport.RecordVideo` | Ctrl+Alt+V |  |
| View | Zoom in timeline | Make the bars of the arrangement timeline wider (the score zoom is View > Zoom in). | `Timeline.ZoomIn` | Ctrl+Alt+Shift+OemPlus |  |
| View | Zoom out timeline | Make the bars of the arrangement timeline narrower. | `Timeline.ZoomOut` | Ctrl+Alt+Shift+OemMinus |  |
| View | Snap clips on / off | Turn snapping of audio and MIDI clips on or off (right-click the snap button for its settings). | `Timeline.Snap` | Alt+S | Common default. |
| Transport | Arm track for recording | Monitor the input (audio or MIDI) through the selected track and record it with Record. | `Track.Arm` | — | No default key for this either. |
| View | About | Show the About window with the version and the licence. | `Help.About` | — |  |
| View | Stylesheet | Open the Preferences window on the page you used last (the same window as Options > Preferences; it has no menu row of its own). | `Options.Stylesheet` | — |  |
| Bars and sections | Clear bar | Remove every note from the bar at the cursor (Bar > Clear bar). | `Bar.EmptyBar` | — |  |
| Transport | MIDI / Audio setup | Open the MIDI and audio setup page of the settings (Options > MIDI / Audio setup). | `Sound.AudioSetup` | — |  |
| Transport | Test selected track output | Play a short test sound through the output of the selected track (Track > Test selected track output). | `Sound.TestOutput` | — |  |
| File and tabs | Collect media | Copy the audio files the song uses from outside its own folder into the song's media folder (File > Collect media). | `File.CollectMedia` | — |  |
| File and tabs | Find missing media | Look for the linked audio files that are missing and relink them (File > Find missing media). | `File.FindMissingMedia` | — |  |
| Notes and tracks | Add Audio / MIDI track | Add an empty audio / MIDI track at the end of the song (Insert > Track > Audio / MIDI track). | `Track.AddAudio` | — |  |
| Bars and sections | Insert bar after | Insert an empty bar after the selected bars, or after the bar at the cursor (Insert > Bar > After selected). | `Bar.InsertAfter` | — |  |
| Bars and sections | Insert several bars | Ask how many bars to insert and where (before or after the selected bars, or at the end of the song), as one undo step (Insert > Bar > Several bars). | `Bar.InsertSeveral` | — |  |
| Bars and sections | Add bar at the end | Add an empty bar at the end of the song (Insert > Bar > At end; the Structure tab's Add bar at the end tool). | `Bar.Append` | — |  |
| Bars and sections | Tempo change | Change the tempo from the bar at the cursor on (Insert > Tempo change; the Tempo change tool). | `Tool.composition:tempo` | — |  |
| Editing | Insert lyrics | Open the Lyrics pane and put the cursor in it (Insert > Lyrics). | `Insert.Lyrics` | — |  |
| Editing | Insert audio file | Pick an audio file and place it at the cursor time on the selected audio / MIDI track, or on a new one when the selected track is a tab track (Insert > Audio file). | `Insert.AudioFile` | — |  |
| Editing | Insert MIDI file | Pick a MIDI file and place it as a MIDI clip at the cursor time, on the same track rules as Insert audio file (Insert > MIDI file). | `Insert.MidiFile` | — |  |
| Editing | Insert empty MIDI clip | Add an empty MIDI clip one bar long at the cursor time on the selected audio / MIDI track's first free lane (Insert > Empty MIDI clip). | `Insert.EmptyMidiClip` | — |  |
| Notes and tracks | Add Bass | Add a bass track. | `Track.AddBass` | — |  |
| Notes and tracks | Add Drums | Add a drum track. | `Track.AddDrums` | — |  |
| Notes and tracks | Add Keys | Add a keyboard track. | `Track.AddKeys` | — |  |
| Bars and sections | Duplicate bar | Copy the bar at the cursor into the bar after it. | `Bar.Duplicate` | — |  |
| Bars and sections | Triplet feel | Toggle the triplet feel of the bar. | `Bar.TripletFeel` | — |  |
| Bars and sections | Double bar | Toggle a double bar line at the end of the bar. | `Bar.DoubleBar` | — |  |
| Bars and sections | Repeat one bar | Mark the bar as a repeat of the bar before it (one-bar simile). | `Bar.RepeatOneBar` | — |  |
| Bars and sections | Repeat two bars | Mark the bar as a repeat of the two bars before it (two-bar simile). | `Bar.RepeatTwoBars` | — |  |
| View | Tablature + standard | Show both the tablature and the standard notation. | `View.NotationBoth` | — |  |
| View | Tablature only | Show only the tablature. | `View.NotationTab` | — |  |
| View | Standard notation only | Show only the standard notation. | `View.NotationStaff` | — |  |
| View | Dark score page | Draw the score page in dark colours. | `View.ScoreThemeDark` | — |  |
| View | Light score page | Draw the score page in light colours. | `View.ScoreThemeLight` | — |  |
| View | Reset all panels to default positions | Put every dockable panel back at its default position. | `View.ResetPanels` | — |  |
| View | Zoom 75% | Set the score zoom to 75 %. | `View.Zoom75` | — |  |
| View | Zoom 100% | Set the score zoom to 100 %. | `View.Zoom100` | — |  |
| View | Zoom 150% | Set the score zoom to 150 %. | `View.Zoom150` | — |  |
| Durations | Whole | Set the note value to a whole note. | `Note.Whole` | — |  |
| Durations | Half | Set the note value to a half note. | `Note.Half` | — |  |
| Durations | Quarter | Set the note value to a quarter note. | `Note.Quarter` | — |  |
| Durations | Eighth | Set the note value to an eighth note. | `Note.Eighth` | — |  |
| Durations | Sixteenth | Set the note value to a sixteenth note. | `Note.Sixteenth` | — |  |
| Durations | 32nd | Set the note value to a 32nd note. | `Note.ThirtySecond` | — |  |
| Durations | 64th | Set the note value to a 64th note. | `Note.SixtyFourth` | — |  |
| Note effects | Shift slide | Shift slide on the selected note. | `Note.ShiftSlide` | — |  |
| Note effects | Wide vibrato | Wide vibrato on the selected note. | `Note.WideVibrato` | — |  |
| Note effects | Artificial harmonic | Artificial harmonic on the selected note. | `Note.ArtificialHarmonic` | — |  |
| Note effects | Tapping | Tapped note. | `Note.Tapping` | — |  |
| Note effects | Slap | Slapped note. | `Note.Slap` | — |  |
| Note effects | Pop | Popped note. | `Note.Pop` | — |  |
| Note effects | Tremolo picking | Tremolo picking on the selected note. | `Note.TremoloPicking` | — |  |
| Note effects | Wah open | Open wah on the selected note. | `Note.WahOpen` | — |  |
| Note effects | Wah close | Closed wah on the selected note. | `Note.WahClose` | — |  |
| Note effects | Brush down | Strum the chord with a downward brush stroke. | `Note.BrushDown` | — |  |
| Note effects | Brush up | Strum the chord with an upward brush stroke. | `Note.BrushUp` | — |  |
| Note effects | Arpeggio down | Play the chord as a downward arpeggio. | `Note.ArpeggioDown` | — |  |
| Note effects | Arpeggio up | Play the chord as an upward arpeggio. | `Note.ArpeggioUp` | — |  |
| File and tabs | Exit | Close TabForge; the usual unsaved-changes prompt still applies. | `File.Exit` | — |  |

## FX chain window (only while the FX chain window has the focus)

These commands have their own key scope: the same key may also be bound to a main-window command. They are set in Settings > Shortcuts, and the FX menu, Chains menu and the container menu show the live key.

| Command | What it does | Command id | Default key |
|---|---|---|---|
| Add plug-in | Add a plug-in to the end of the chain. | `FxChain.AddPlugin` | — |
| Remove plug-in | Remove the selected plug-ins (one undo step). Acts by key only while the plug-in list has the focus. | `FxChain.RemovePlugin` | Delete |
| Cut plug-ins | Copy the selected plug-ins with their settings, then remove them. | `FxChain.Cut` | Ctrl+X |
| Copy plug-ins | Copy the selected plug-ins with their settings. | `FxChain.Copy` | Ctrl+C |
| Paste plug-ins | Paste the copied plug-ins after the selected row, in this chain or the FX window of another track. | `FxChain.Paste` | Ctrl+V |
| Duplicate plug-ins | Add a copy of the selected plug-ins right after them. | `FxChain.Duplicate` | Ctrl+D |
| Select all plug-ins | Select every row of the chain. | `FxChain.SelectAll` | Ctrl+A |
| Show generic controls | Show the focused plug-in's parameters as searchable sliders in place of its own window (VST3, CLAP, VST2); also shown by itself when the plug-in's own window cannot open, and in the right-click menu of a plug-in row. Acts by key only while the plug-in list has the focus. | `FxChain.ShowGenericControls` | — |
| Save FX chain | Save the chain as a chain file. | `FxChain.Save` | Ctrl+S |
| Load FX chain | Load a saved chain, replacing this one. | `FxChain.Load` | Ctrl+O |
| Add FX chain to the end | Load a saved chain after the plug-ins already there. | `FxChain.AddToEnd` | — |
| Clear FX chain | Remove every plug-in and container. | `FxChain.Clear` | — |
| Save FX chain for other hosts | Write the chain as a .RfxChain file. | `FxChain.SaveForHosts` | — |
| New container | Add an empty container behind the focused row. | `FxChain.NewContainer` | — |
| Put selected in a new container | Move the selected rows into a new container. | `FxChain.GroupSelected` | Ctrl+G |
| Dissolve container | Remove the focused container; its plug-ins stay. | `FxChain.Dissolve` | Ctrl+Shift+G |
| Rename container | Type a new name for the focused container. | `FxChain.Rename` | F2 |
| Delete container with its plug-ins | Remove the selected containers and their plug-ins. | `FxChain.DeleteContainer` | — |

## Dropping files on the timeline

- Drag audio (.wav, .mp3, .flac, .ogg, .aif/.aiff, .m4a, .wma) or MIDI (.mid, .midi) files from Windows or from a plug-in editor onto a track. A translucent block shows where they will land: at the snapped position (hold Alt while dragging to place freely), as long as the files, on the lane under the pointer when it is free there, otherwise on the first free lane, or on a new lane (shown opening under the track). Below the last track a new track opens. One drop is one undo step.
- A MIDI file becomes a MIDI clip that plays through the track's instrument and chain, placed beat for beat on the song's tempo. Plug-in temp files and in-memory files are copied into the song's media folder.
- Song files (.tforge, .gp, .gp3, .gp4, .gp5, .gpx) dropped anywhere on the window open in new tabs.
- No command or key: dropping is mouse-only (*Add audio file…* on a lane's right-click menu places files the same way).

## Audio and MIDI clips (only while a clip or clip lane is selected)

These share keys with score commands on purpose: they act only while a clip is selected (click a clip) or a clip lane was clicked. Clicking the score gives the keys back to note editing.

| Function | Description | Command id | Default |
|---|---|---|---|
| Delete clip | Delete the selected clip. | `Clip.Delete` | Delete |
| Deselect clip | Deselect the clip. | `Clip.Deselect` | Escape |
| Move clip left / right | One beat earlier / later. | `Clip.NudgeLeft` / `Clip.NudgeRight` | Left / Right |
| Move clip left / right (fine) | 10 ms earlier / later. | `Clip.NudgeLeftFine` / `Clip.NudgeRightFine` | Shift+Left / Shift+Right |
| Drag a clip | Drag to another lane, another track or below the last track (new track); Ctrl+drag copies, Alt places freely, Esc cancels. | mouse | |
| Lane above / below | Move the clip to the lane above / below (a new lane under the last). | `Clip.LaneUp` / `Clip.LaneDown` | Up / Down |
| Copy / cut / paste clip | Paste goes to the lane position last clicked. | `Clip.Copy` / `Clip.Cut` / `Clip.Paste` | Ctrl+C / Ctrl+X / Ctrl+V |
| Duplicate clip | Right after itself. | `Clip.Duplicate` | Ctrl+D |
| Copy / cut / paste track | While a track row of the track list has the focus (not the score or timeline); Paste goes after the focused track under a unique name. Also in the track row's right-click menu. | `TrackRow.Copy` / `TrackRow.Cut` / `TrackRow.Paste` | Ctrl+C / Ctrl+X / Ctrl+V |
| Duplicate track | Right after itself, while a track row has the focus. | `TrackRow.Duplicate` | Ctrl+D |
| Delete track (track row) | Asks first (Enter keeps the track); undo restores it. | `TrackRow.Delete` | Delete |
| Delete selected bars | While bars are selected on the timeline and the timeline has the focus (a drag across bars gives it the focus), or "Delete…" in the range menu: opens a prompt (clear, remove and close the gap, insert a gap before or after; All tracks (default) or This track; arrows, Enter, Esc). "Remember my answer" makes Delete do that directly (Settings > Editing > Safety turns the prompt back on). | `Range.Delete` | Delete |
| Delete selected bars (leave a gap) | Empties the bars of every track and leaves a gap (the bar count, sections and clips stay). | `Range.Clear` | |
| Delete selected bars (close the gap) | Removes the bars and closes the gap: later bars, sections, markers and clips move earlier, clips inside go, clips across an edge are cut. One track: that track shifts left and empty bars fill its end. | `Range.Remove` | Ctrl+Delete |
| Insert a gap before the selection | Empty bars as long as the selection in front of it; the selection and later clips move later. | `Range.InsertBefore` | Ctrl+Shift+Space |
| Insert a gap after the selection | Empty bars as long as the selection right after it. | `Range.InsertAfter` | |
| Split clip | At the edit cursor (the spot last clicked on the lane), or under the playhead; both parts keep offset, gain, pitch and speed. | `Clip.Split` | S |
| Glue clips | Joins the clip with the clips that continue it on its lane (same file, speed, pitch and level). | `Clip.Glue` | Ctrl+Shift+G |
| Reset clip fades | Removes the fade-in and fade-out (drag the handles at the clip's top corners to set them). | `Clip.FadeReset` | |
| Mute clip | Mute or unmute. | `Clip.Mute` | Ctrl+M |
| Clip properties | Name, volume, pitch, speed. | `Clip.Properties` | F2 |
| View | Mixer | Open the mixer: track and group levels, pan, pitch, sound source and FX chains. | `View.Mixer` | — |  |
| View | Horizontal score scrolling | Switch the score between wrapped lines (scroll down) and one line (scroll right). | `View.HorizontalScroll` | — |  |
| View | Follow playback on / off | Turn the score and timeline following the playhead on or off. The same setting as Preferences > Playback > Follow > Follow playback. | `View.FollowPlayback` | Ctrl+Shift+F |  |
| View | Smooth page-turn follow | Switch playback follow between instant and smooth (glided) page turns. | `View.SmoothFollow` | — |  |
| View | Show / hide left strip | Show or hide the slim icon strip at the left of the window (and its Composer panel with it). | `View.ToggleLeftStrip` | — |  |
| View | Show / hide Composer | Open or close the Composer panel beside the left strip. | `View.ToggleComposer` | — |  |
| View | Show strip button | Show or hide the left strip's toggle icon at the left end of the menu bar (View > Show strip button). | `View.ShowStripButton` | — |  |
| View | Show strip on start | Choose whether the left strip shows when TabForge starts (View > Show strip on start). | `View.ShowStripOnStart` | — |  |
| View | Highlight playing bar | Shade the whole bar that is playing (staff and tab) with a translucent band behind the notes; on by default and subtle (10% opacity). Colour, opacity and "Also show the cursor's bar when stopped" are in Preferences > Appearance > Playback look (the "when stopped" option under More options). | `View.PlayingBar` | — |  |
| View | Show notes in each track lane | Draw the notes of each track inside its lane in the arrangement overview (View > Show the notes in each track lane). | `View.ArrangementIndividualNotes` | — |  |
| View | Show one line per track lane | Draw each track's lane as one continuous line in the arrangement overview (View > Show one continuous line per track lane). | `View.ArrangementContinuousBlocks` | — |  |
| View | Show tracks in groups | Show or hide a header per mixer group in the track list (same setting as the Mixer's "Groups in track list" box and the track list's right-click menu; off by default). | `View.ShowTrackGroups` | — |  |
| View | Focus track on / off | Turn Focus track on or off: while it is on, the selected track plays louder and the other tracks follow your settings (the same as the Focus track icon on the left strip). Also works while a tool window or plug-in editor is in front. | `Transport.FocusTrack` | Ctrl+Alt+F |  |
| View | Focus track settings | Open the Focus track settings: how much louder the selected track goes and what the other tracks do (the same as right-clicking the Focus track icon). | `Transport.FocusTrackSettings` | — |  |
| View | Track FX chain | Open the selected track's FX (plug-in) chain. | `Track.FxChain` | — |  |
| View | Auto-resize track list to fit | Turn on / off growing and shrinking the track list to fit all tracks and group rows. | `View.AutoFitTrackList` | — |  |
| View | Reset track row height | Put the track rows back to their default height (stretched by dragging the track list's splitter) and fit the track list to them. Double-click the splitter does the same. | `View.ResetTrackRowHeight` | — |  |
| View | Plug-in wiring | Open the wiring window (audio pins, sidechain 3/4, MIDI input, channel filter and MIDI output forwarding) of the selected track's selected plug-in. | `Track.Wiring` | — |  |
| View | Manage linked audio approvals | Open the Linked audio window: folders on network locations or removable drives this song is waiting on, and the approvals you gave earlier (revoke them there). Also in Preferences > Files & Backups. | `Media.ManageApprovals` | — |  |
| View | Master FX chain | Open the master effects chain (applied to the whole mix after the group buses). | `Mixer.MasterFx` | — |  |
| View | Mixer: Monitor FX | Open the monitoring effects chain (e.g. speaker calibration). It plays after the master, live only: never included in renders or exports. | `Mixer.MonitorFx` | — |  |
| View | Mixer: collapse all groups | Collapse every mixer group to its group row (the track list's group boxes follow). | `Mixer.CollapseAllGroups` | — |  |
| View | Mixer: expand all groups | Expand every mixer group to show its tracks. | `Mixer.ExpandAllGroups` | — |  |
| View | Mixer: group rules | Open the group rules editor: which instruments go in which mixer group. | `Mixer.GroupRules` | — |  |
| View | Group bus FX chain | Open the effects bus chain of the selected track's mixer group (its tracks sum into it before the master). | `Mixer.GroupFx` | — |  |
| View | Plug-in MIDI processing | Open the MIDI processing window (filter, transpose, drum map, velocity, humanize, delay, program / CC, log) of the selected track's selected plug-in. | `Track.MidiProcessing` | — |  |
| View | Clear scale highlight | Remove the highlighted scale from the fretboard and keyboard. | `View.ClearScale` | — |  |
| View | Scale highlight brighter | Make the scale highlight on the fretboard and keyboard 10% stronger (up to 150%). The same setting as Preferences > Fretboard > Appearance > Scale highlight strength. | `View.ScaleHighlightBrighter` | — |  |
| View | Scale highlight dimmer | Make the scale highlight on the fretboard and keyboard 10% weaker (down to 10%). The same setting as Preferences > Fretboard > Appearance > Scale highlight strength. | `View.ScaleHighlightDimmer` | — |  |
| View | Show or hide the Add-track lane | Show or hide the Add track strip under the last track. The same setting as Preferences > Timeline & Tracks > Show the Add-track lane. | `View.ToggleAddTrackLane` | — |  |
| View | Toggle lines between tracks | Show or hide the thin lines between track rows in the timeline and the track list. The same setting as Preferences > Timeline & Tracks > Show lines between tracks. | `View.ToggleTrackLines` | — |  |
| View | Cycle playback position marker | Switch the timeline's playback position marker between Line (default), Bar marker and Both. The same setting as Preferences > Timeline & Tracks > Playback position marker. | `View.CyclePlayheadStyle` | — |  |
| View | Cycle fretboard string spacing | Switch the fretboard string spacing between Compact, Natural (default) and Wide (at most 1.5x natural). The same setting as right-click the fretboard > Appearance > String spacing. | `View.CycleStringSpacing` | — |  |
| View | Scale finder | Find which scales the selected notes (or the whole song) fit, or pick any scale, and highlight it on the fretboard. | `Tools.ScaleFinder` | — |  |
| View | Chord finder | Show the notes of a chord for a root and type, and insert its name on the beat under the score cursor. | `Tools.ChordFinder` | — |  |
| View | Song stats | Show the number of tracks, bars, notes and sections in the song. | `Tools.SongStats` | — |  |
| View | Tuner | Open the chromatic tuner: the note and cents of the sound on the armed input, with the selected track's string tunings. | `Tools.Tuner` | — |  |
| View | Global tuning | Retune every pitched track of the song by the same amount: open the tuning window, pick a tuning and apply it in one undo step. | `Tools.GlobalTuning` | — |  |
| View | Preview note sound | Turn the note sound preview on or off, the same as Options > Preview note sound. | `Tools.PreviewNotes` | — |  |
| View | Preset manager | Open the preset manager: every saved plug-in preset, FX chain, container, MIDI chain, MIDI processor preset and drum map in one window, to rename, copy, reorder, delete and search (same as Tools > Preset manager). | `Tools.PresetManager` | — |  |
| View | Help | Open the Help window: every chapter, with a search box (Help > Help). Pressing it again brings the open window to the front. | `Help.Open` | F1 |  |
| View | Check for updates | Ask GitHub whether a newer TabForge release exists (one anonymous HTTPS request). | `Help.CheckForUpdates` | — |  |

## Hotkey 1 and Hotkey 2

Every command has two shortcut slots in **Settings → Shortcuts**: Hotkey 1 (the key shown in the tables above and in menus and tooltips) and Hotkey 2, an optional extra key for the same command. Each slot has its own button and its own **Clear**; **Reset** returns both to their defaults. A key can belong to only one slot of one command per context: pressing a key that is already used offers **Reassign**, which takes it from the other slot only. If a Hotkey 1 and a Hotkey 2 ever name the same key, the Hotkey 1 wins. Settings files saved before Hotkey 2 existed load as Hotkey 1; a command whose Hotkey 1 was changed or cleared there never gets a default Hotkey 2 added behind your back.

## Keeping presets current

Presets are stored as *differences* from the defaults (`HotkeyPresets` in `Services/Hotkeys/HotkeyCatalog.cs`). A new command or palette icon automatically appears in every preset with its default key; only add a preset override when that application binds it differently. Keys on the numeric keypad for fret entry, arrows, Home/End, Insert/Delete beat and +/- durations stay fixed editor keys.

## Global tuning button (arrangement header)
- Left-click fork icon: global tuning window (presets + per-string, all instruments). Setting: Timeline > Developer > 'Tuning icon opens the global tuning window' (default on).
- Left-click number: type a semitone shift. Double-click: edit the number inline (Enter / click away saves, Esc cancels).
- Right-click: quick menu (+1 / -1 / Tune by / window / back to original).

## Track volume / pan
- .gp5-style 0-16 volume and -8..+8 pan sliders with the value on the handle; double-click resets (volume 13, pan 0). Settings > Timeline & Tracks > Track list: slider or knob.

## Sliders (control behaviour, not bindable commands)
- Double-click the slider: back to its default.
- Double-click the number beside it: type a value ("60", "-6 dB", "2.5 kHz"; comma decimals). Enter or clicking away applies, Esc cancels. Sliders that print the value on the handle have no separate number to type in.

## Rotary knobs (control behaviour, not bindable commands)
- Drag (circular or up/right), mouse wheel, arrow keys: change the value. Shift = fine.
- Double-click, right-click, or F2 / Enter on a focused knob: type an exact value ("2.1", "-6 dB", "75%", "2:1", "100 ms"; comma decimals). Enter or clicking away applies, Esc cancels, a red outline marks an invalid entry. A knob with its own right-click menu has "Type value…" as the first item.
- Ctrl+click (or Home): reset to the default. This replaces the old double-click reset on knobs.
- Not in the hotkey presets: these are control gestures, not commands.


## Loop (transport)
- Left-click / F9 toggles; right-click opens loop settings: number of loops (empty/∞ = forever; loops-left badge beside the button), count-in before every loop, simple loop or speed trainer (from % to %, +% per loop).
- Section right-click > Loop section (ticked while that section loops; click again to stop).

## Metronome
- Boosted (layered) click on by default; count-in volume slider (default 70%).


## Selected area (timeline)
- Drag across bars (lanes or ruler) to select an area; it stays highlighted even with loop off. Play plays normally; with Loop on it loops the area.
- Right-click inside the area: Copy / Cut / Paste before / Move (area pulses, click the new position; Esc or right-click cancels) / Delete / Loop / Skip during playback / Clear selection.

## Count-in
- Right-click the count-in button: volume (default 70%), length 1-4 bars, click sound.


## Score appearance
- Score right-click > Playback appearance > Text & fonts…: per area (fret numbers, techniques, chords, text/lyrics, bar info, header, other) font, size, bold, italic, colour, outline colour + thickness. Live preview; Cancel restores.
- Playback highlight colour (Custom) / duration glow colour: colour chooser with preset dropdown, swatches, hue/saturation/brightness and hex (live preview).


## Instruments
- Track instrument button (timeline): six quick picks, then every GM family as a hover submenu with badges (all 128 GM programs + GM drum kits), plus VST instruments.
- Track properties > Instrument > Change...: searchable catalogue with pictures (type to filter, Enter picks the first match, double-click selects). Drum kits switch the track to channel 10; the badge background follows the track colour.


## Add track
- **Insert > Track > Tab track…** (and the Add track lane under the last track) opens the Add track window: the same window as Track properties (instrument catalogue via *Change…*, MIDI program/channel, mixer, tuning, frets, capo card, name, colour, notes). It adds at the end of the song; Cancel adds nothing. Insert > Track > Bass / Drums / Keys still add a default track instantly at the end.
- In Sections, **Add at cursor…** shows the starting bar before adding a marker. Click a section or select it and press Enter to navigate. Edit opens its displayed colour; with similar-section matching enabled, a colour change applies to that name group.

## Instrument panel and scale finder
- The instrument panel matches the track out of the box: a fretboard with the track's own strings for stringed instruments (guitar, bass, oud, cello, violin, ukulele, mandolin, banjo… by name or GM program), drum pads for drums, and a keyboard (88 keys) for piano, winds, brass, synths and everything else. Settings > Fretboard & Keyboard > *Default instrument view* can instead always show a fretboard, keyboard or drums; *Keyboard size* picks 88/76/61/49/37/25 keys (smaller keyboards follow the notes).
- Right-click the instrument panel: *Show this track as* (this track only) or *Show all tracks as* (every track, this session); *Keyboard size* when a keyboard is shown. Bindable: *Switch instrument view* (cycles this track; no default key).
- Right-click > *Scale* > *Select scale* (quick list) or *Find scale…*; also Tools > Scale finder… and the **Scales** button under the colour legend beside the fretboard (top-right in keyboard/drums view). Bindable: *Scale finder* (no default key).
- Scale popup (the **Scales** button or Tools > Scale finder…, same shortcut): the detected scales with an Auto or "Manual: D minor" badge and a "Back to Auto" link, read-from choices (this section, whole song, song key, or the selected bars when the song has a selection) and listen-to choices (selected track or all pitched tracks), scale families to consider, and a pick that sticks to the section and track. "More scales…" lists every scale in all 12 keys under family headers with a "Find a scale…" box. The fretboard look there (show on or off, five styles, colour swatches, opacity, emphasise the root, dim outside notes, only on the frets in view) applies live to the fretboard and keyboard. The status bar readout opens the same popup.
- Right-click > *Scale* > *Clear selection* removes the highlighted scale. Bindable: *Clear scale highlight* (no default key).
- The keyboard view highlights the scale's keys like the fretboard (the root more strongly), with the same right-click scale tools.
- Right-click > *Appearance* (saved for every song and window; also Settings > Fretboard & Keyboard): *Key colours* on the keyboard (match the theme: grey in dark, white in light; or always grey / white); *Scale highlight style* (Dots, Rings, Cell tint, Note names or Degrees) and *Scale highlight colour* swatches with opacity; on the fretboard, *Fret marker colour* and *Fret marker brightness* for the position dots (default: slightly brighter than before; *Original* restores the old look).
- Songs double-clicked in Explorer open as a new tab in the running TabForge (Settings > Files & Backups > *Open songs from Explorer in*: a new tab, the default, or a new window).
- Note > Shift pitch down on an open string moves the note to the same pitch on the next lower free string.
- **Fretboard look**: wood that follows the theme (dark rosewood, light birdseye maple; tiled, never stretched), binding rails, inlay dots, fret wires at true 12-TET places; a sounding string vibrates for its note's length. **Drag a drawn capo** to another fret: one undo step on release (not yet tried in the running app).

## Mixer and FX chains
- **Mixer** button (fader icon, beside the tuning fork) or the *Mixer* hotkey: one strip per track, grouped **by instrument** (Guitars, Basses, Keys — piano, organ, synth —, Drums, Other), **compact** (Guitars, Basses, Drums, all other instruments) or **no groups**. The group strip in front of each group sets level (%), pan and pitch (semitones) for all its tracks, with group mute / solo. Right-click a track strip to move it to another group. Changes are live and undoable, and saved with the song.
- **FX button** on each track row (before Mute) and mixer strip, in the usual style: *FX* opens the track's chain; the power symbol switches the track between its plug-in chain (on, green) and Windows MIDI (off).
- **FX chain window** : drag to reorder, tick to enable / bypass, Delete to remove, double-click to float a plug-in's window. The selected plug-in's controls are docked in the window (or floating, optionally on top), with a bar for presets (**+** saves / deletes your own), channel wiring, role (Auto / Instrument / Effect), wet and bypass. FX menu: save / load / append FX chains (`.tfchain`), clear. *Add…* lists plug-ins with vendor, format and role, filters as you type, shows scan progress, identifies unknown plug-ins in the background, adds folders or a single .vst3 / .dll file (64-bit VST2 and VST3); *Folder settings…* opens Settings > Audio & Plug-ins (remembered plug-in list is opt-in).
- **MIDI sound** (tick in the chain window and the mixer's MIDI column): with the chain on, the track's General MIDI sound also plays. With effects and no VST instrument, that sound is rendered by the audio engine (Windows' own `gm.dls` bank) so the effects shape it; this built-in synth runs only in that case. Off: only a VST instrument sounds.
- **Audio engine**: plug-ins run in a separate process (TabForge.exe, audio-engine mode). With *Play the whole song through the audio engine* on (the default) every song's tracks play on the engine; with it off the engine runs only for tracks with plug-ins, audio clips or armed audio input, and it is kept warm for a few minutes after the last such track stops. Windows MIDI tracks (when that option is off) are delayed by the engine's latency so everything stays in time. A plug-in that crashes or freezes is named in the status bar, switched off, and the engine restarts without it. It stays off until you allow it again: select it in its FX chain window and press *Allow again*, or use Settings > Audio & Plug-ins > More options > *Plug-ins switched off after a crash*, which lists every switched-off plug-in with an *Allow again* button. Allowing again only takes it off that list (it loads on the next playback); it does not approve an untrusted file, which stays blocked until you approve it.
- **Settings > Audio & Plug-ins** (and **Recording** for the input): audio driver (WASAPI shared / exclusive, ASIO, DirectSound), output device, sample rate, buffer size; **plug-in folders** (a list with *Add folder…* and *Remove*; the *Common plug-in folders* list has *Reset to defaults*; only the plug-in folders are scanned unless *Also scan the standard VST folders* is on); *Run each plug-in in its own process* (off by default: plug-ins share one engine process, separate from TabForge). *Recording offset (ms)* (Audio input; a numeric setting, not a hotkey command): shifts new takes on top of the input latency the device reports; positive moves them earlier (use it when recordings sound late).
- **Saving as .gp** a song that uses plug-ins, FX or mixer groups asks once per song: *.gp with the audio settings inside* (recommended), *clean .gp + .tfaudio file* (most compatible with other programs; TabForge re-applies the .tfaudio when it opens the .gp), or *.tforge*. Songs without these settings save as .gp exactly as before. Exporting to .gp folds group levels and pan into each track.

## Mix Table
- F10: Mix Table for the selected beat (instrument, volume, pan, chorus, reverb, phaser, tremolo, tempo; transition; all tracks). Red dot above the beat in the score and in the timeline lane. Imported from .gp5 automations.

## Context menus from the keyboard
- **Shift+F10** or the **Menu** key opens the right-click menu of the part that has the focus, with the first item focused (arrow keys move, Enter chooses, Esc closes). A control gesture, not in Shortcuts.
- **Score**: the note menu on a note or selection, the score menu elsewhere, opened at the caret.
- **Timeline**: the selection menu when bars are selected, otherwise the bar menu for the playing or current bar.
- **Fretboard / keyboard panel**: its menu. The panel is a Tab stop and shows an outline while it has the focus (clicking it still leaves the focus on the score).

## Misc
- Ctrl+O opens in the current tab, Ctrl+Shift+O in a new tab.
- Esc clears a selected timeline area.
- Save prompt: Y = save, N = don't save, Esc = cancel.
- Track colour: right-click the swatch for named colours (left click does nothing).
- Loop settings: 'Loop button loops what is playing' (off by default: Loop with no area loops the whole song).
- Count-in settings: only from bar 1, before every section, before every loop repeat.


- **Resize a section**: drag the left/right edge of a section block in the timeline (cursor turns to a resize arrow). Shrinking leaves empty bars; growing into a neighbour pushes it along. Undoable.

- **+ / - (duration)**: .gp5 style � + makes the note shorter (8th to 16th), - makes it longer. Settings > Editing > Note entry > 'Plus key lengthens notes' swaps them.
- **Free rhythm entry** (default): durations, dots and tuplets can always be changed; bars that don't add up turn red. Settings > Editing > Note entry > 'Prevent rhythms that overfill a bar' blocks such changes instead.

- **Add section (M)**: adds a section at the cursor bar (also the Sections panel's Add button, and right-click on the timeline's section lane: *Add section at bar N*). If a section already starts there, it opens that section's title.
- **Moving sections**: drag a section block to move the section together with its bars (other sections make room); **Ctrl+drag** moves only its marker into free bars (the bars stay put). Drag an edge to resize. The section tooltip explains this.

- **Score scrolling** (right-click the score > Score scrolling): *Vertical* wraps the bars into lines and scrolls down; *Horizontal* puts the whole score on one line that scrolls (and follows playback) to the right, with a horizontal scrollbar. Independent of *Score layout* (page / continuous). Bindable as *Horizontal score scrolling* (no default key).
- **Follow playback** (right-click the score): *Page turn* (default) jumps half a page, or to the next line, when the playhead nears the edge; *Smooth page turn* makes the same turns but glides them (~0.2 s at the display refresh rate, idle in between). Bindable as *Smooth page-turn follow* (no default key).
