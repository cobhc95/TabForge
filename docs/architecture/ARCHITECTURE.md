# Architecture and source map

## Quick lookup

Paths below start in `Source/src/TabForge.Core/` or `Source/src/TabForge.Avalonia/`. Search the named symbol first. Default ripgrep searches omit generated network weights. Use `git ls-files '*NetWeights.cs' '*/Networks/*.bin'` for the payload inventory.

| Symptom | Start here | Next boundary |
| --- | --- | --- |
| Choice buttons | Avalonia `Platform/AvaloniaStateStyles.cs` → `ChoiceClass` | Apply the class to a ToggleButton. Theme brushes and state priority live in `ChoiceFace`. See `ControlStatesTests`. |
| Staff or tab clipped | Core `Score/ScoreCursorSight.cs` → `CombinedStaffLayout` | Avalonia `Platform/ScorePreviewView.Sight.cs` chooses the system. `.Reflow.cs` handles resizing. |
| Wrong bar after seek or playback | `ScorePreviewView.cs` → `RevealBar` or `FollowPlayhead` | `ScorePlayheadFollower` applies Core `FollowScrollPolicy`. Check `ScorePreviewFirstSystemTests` and `ScoreCursorSightTests`. |
| Drum import | Avalonia `Views/DrumsToTabWindow.cs` → Core `Features/DrumsToTab/DrumTranscriber.cs` | `DrumHitDetector` → `DrumGrid` → `DrumNotation`. Preview text lives in `DrumTranscriber.Preview.cs`. `DrumImport` edits the song. `DrumRests` fills gaps after duration prediction. Check `DrumRestTests` before changing the model. |
| Picture import | Core `Services/Import/Pdf/Raster/RasterPageReader.cs` → `Measure`, `ReadSheet` | `.Frets.cs` handles fret glyphs. `RasterRhythm` reads durations. `.Write.cs` maps pixels into PDF coordinates and review items. |
| Sheet reader (networks) | Core `Services/Import/Pdf/Net/SheetReader.cs` → `Read` | Tried first for pages that are pictures. `RasterPhoto.Sheet` cuts a far-away sheet of paper out of a photo, `SheetLevel` turns a tilted page level, `SheetPageFinder` finds staves and text (`SheetTextCut` parts the text into lines, `Closeup` reads a picture of a few bars again at page size), `SheetSnap` lays them on their lines, `SheetApart` takes out what hangs from the staff next to it, `SheetStrips` cuts them flat, `SheetNets` runs the networks, `SheetJoin` sees the lines that join staves and `SheetParts` sorts the staves of several parts or a piano, `SheetDecoder` and `SheetValues` make bars that add up (`DropFaintLines` takes out a bar line that is none), `SheetVoices` keeps two voices on one staff in step, `SheetHeader` reads tuning and tempo, `SheetSongBuilder` writes the song. The older picture import takes over when it finds nothing it can read. |
| Model fails to load | Search `SelfTests` for the model class | Check the feature layout against the training harness before inspecting generated data. |

## Layers and processes

- **Audio.Contracts** owns engine and render IPC records, message limits and shared memory, plus the small kernel both processes run: the MIDI processor chain, the plug-in instance contract, plug-in file classification and the app folder layout. It references no TabForge project.
- **Core** references Audio.Contracts and owns models, editing, playback, formats, validation, and framework-neutral platform ports. It never references Avalonia.
- Inside Core the folders form four layers, lowest first. A folder names only namespaces of its own layer and of the layers below it (ArchitectureGuardTests; the exceptions left are in LayerBaseline.txt and only shrink):
  1. Models: plain data. It names only Models and Audio.Contracts.
  2. Platform: the ports and Theme. It may name Models.
  3. Domain: Audio, Documents, Features, Playback, Plugins and Services. They may name each other.
  4. Presentation: Presenters and Score (the namespaces of the same names). They may name everything below.
- **AudioEngine** references Audio.Contracts only, never Core. The app starts it for audio work. Its device callback, native VST bridge and optional plug-in hosts have separate lifetimes.
- **Avalonia** references Core and AudioEngine. Program selects the process mode. Only Program, Diagnostics and SelfTests name the engine; editor code shares pure code with it through Audio.Contracts, and WineSetup is its one door to the Wine first-run setup (ArchitectureGuardTests). App owns shared services. MainWindow composes per-window UI. Keep drawing and views out of musical timing and serialization.
- **Tests** include a separate xUnit project and an in-app headless suite. Read [Testing](../guides/TESTING.md) before running either.
- **Namespaces** follow folders: a file's namespace is its project's root namespace (TabForge for Core, the project's own name for the others) plus its folder path: the whole path, or its first two folder levels where deeper folders share the second level's namespace. ArchitectureGuardTests lists the few forced exceptions; the files that still differ are in NamespaceBaseline.txt and only shrink.
- **Namespace cycles** are guarded per dependency: every using between two namespaces that reach each other is listed in CycleEdgeBaseline.txt, and the list only shrinks (ArchitectureGuardTests). A new dependency inside a tangle fails, and so does a new cycle.
- **Line length**: no source line is over 300 characters, and the number of lines over 200 only goes down (ArchitectureGuardTests, LongLineBaseline.txt), so the 800-line file budget is not met by packing statements onto long lines.
- **Drag data** is read only through Platform/DragDrop/DroppedFileUris.cs, the one file that names Avalonia's IDataTransfer drag API (ArchitectureGuardTests), so a change of the drag API stays a one-file change.
- **Broad types**: the field counts of PlaybackEngine and AudioEngineClient only shrink (BroadTypeGuardTests, BroadTypeFieldBaseline.txt); state one partial file owns lives in a small sealed collaborator class that keeps its fields private (PlaybackEngineResume, AudioEngineClientAsioProbe).

## Folder owners

Paths are in the repository checkout. The list covers folders with C# or Avalonia markup. Assets, native sources and build tooling have separate lifecycles.

### TabForge.Audio.Contracts

| Folder | Owner |
| --- | --- |
| `Source/src/TabForge.Audio.Contracts/` | Engine and render messages, frame and shared-block layouts |
| `Source/src/TabForge.Audio.Contracts/Builtin/` | Parameter IDs and the pure curve, filter and IR maths shared between engine DSP and UI |
| `Source/src/TabForge.Audio.Contracts/Midi/` | MIDI buffers, the processor chain and the plug-in instance contract |
| `Source/src/TabForge.Audio.Contracts/Midi/Processors/` | Processor catalogue, payloads and pure processing |
| `Source/src/TabForge.Audio.Contracts/Platform/` | Host OS family and the app folder layout |
| `Source/src/TabForge.Audio.Contracts/Platform/Linux/` | Linux process and IPC support |
| `Source/src/TabForge.Audio.Contracts/Platform/Portable/` | Portable fallbacks |
| `Source/src/TabForge.Audio.Contracts/Platform/Windows/` | Windows identity and timer support |
| `Source/src/TabForge.Audio.Contracts/Plugins/` | Plug-in format names, PE and VST3 layout checks, Wine bridge presence |

### TabForge.AudioEngine

| Folder | Owner |
| --- | --- |
| `Source/src/TabForge.AudioEngine/Audio/` | Capture, clip audio, resampling and render sinks |
| `Source/src/TabForge.AudioEngine/Builtin/` | Built-in effect construction and parameters |
| `Source/src/TabForge.AudioEngine/Builtin/Compressor/` | Dynamics compressor |
| `Source/src/TabForge.AudioEngine/Builtin/Delay/` | Delay processor |
| `Source/src/TabForge.AudioEngine/Builtin/Dsp/` | Shared DSP primitives |
| `Source/src/TabForge.AudioEngine/Builtin/Eq/` | Equalizer |
| `Source/src/TabForge.AudioEngine/Builtin/Gate/` | Noise gate |
| `Source/src/TabForge.AudioEngine/Builtin/IrLoader/` | Impulse-response processing |
| `Source/src/TabForge.AudioEngine/Builtin/Limiter/` | Peak limiter |
| `Source/src/TabForge.AudioEngine/Builtin/Reverb/` | Reverb |
| `Source/src/TabForge.AudioEngine/Editors/` | Native plug-in editor handles and windows |
| `Source/src/TabForge.AudioEngine/Host/` | Engine launch modes, framing and command dispatch |
| `Source/src/TabForge.AudioEngine/Isolation/` | Per-plug-in host lifecycle and bounded callback exchanges |
| `Source/src/TabForge.AudioEngine/Mixing/` | Mixer, callback epochs, taps and retirement |
| `Source/src/TabForge.AudioEngine/Output/` | Audio device adapters and output |
| `Source/src/TabForge.AudioEngine/Plugins/` | Plug-in loaders, instances and chain runtime |
| `Source/src/TabForge.AudioEngine/Plugins/Clap/` | CLAP hosting |
| `Source/src/TabForge.AudioEngine/Session/` | Engine session state, devices, plug-ins and recording |
| `Source/src/TabForge.AudioEngine/Synth/` | Built-in General MIDI and SoundFont synthesis |

### TabForge.Avalonia

| Folder | Owner |
| --- | --- |
| `Source/src/TabForge.Avalonia/App/` | Program modes, composition root and application lifetime |
| `Source/src/TabForge.Avalonia/Autosave/` | Window recovery, scheduling and notices |
| `Source/src/TabForge.Avalonia/Capture/` | Screenshot and tutorial capture entry points |
| `Source/src/TabForge.Avalonia/Commands/` | Registration, state and dispatch contracts |
| `Source/src/TabForge.Avalonia/Diagnostics/` | App diagnostics and traces |
| `Source/src/TabForge.Avalonia/Features/` | Ordered window module registration |
| `Source/src/TabForge.Avalonia/Features/Band/` | Band cards, layout, follow, menus and window wiring |
| `Source/src/TabForge.Avalonia/Features/Help/` | Help shell, chapters, reader, search and command registration |
| `Source/src/TabForge.Avalonia/Features/KeyboardMode/` | Practice engine, dock pane, keyboard and pop-out |
| `Source/src/TabForge.Avalonia/Features/LeftStrip/` | Quick strip and Composer UI |
| `Source/src/TabForge.Avalonia/Features/LiveInput/` | Monitoring UI, live strip and tuner |
| `Source/src/TabForge.Avalonia/Features/Lyrics/` | Dock registration, song editor and per-bar editor |
| `Source/src/TabForge.Avalonia/Features/Recording/Presenter/` | Record commands and live take lifecycle |
| `Source/src/TabForge.Avalonia/Features/Recording/View/` | Arm controls, input picker and take overlays |
| `Source/src/TabForge.Avalonia/Features/Video/` | Live video, region capture and export UI |
| `Source/src/TabForge.Avalonia/MainWindow/` | Window construction, tabs and document panes |
| `Source/src/TabForge.Avalonia/MainWindow/Clips/` | File drop, lanes and clip operations |
| `Source/src/TabForge.Avalonia/MainWindow/Editing/` | Edit routing, clipboard and selections |
| `Source/src/TabForge.Avalonia/MainWindow/File/` | Open/save, import/export and media collection |
| `Source/src/TabForge.Avalonia/MainWindow/Menus/` | Menu construction and command routing |
| `Source/src/TabForge.Avalonia/MainWindow/Timeline/` | Timeline gestures, sections and zoom commands |
| `Source/src/TabForge.Avalonia/MainWindow/Tools/` | Tool window registrations that still live in the shell |
| `Source/src/TabForge.Avalonia/MainWindow/Tracks/` | Track actions, selection, and re-record commands |
| `Source/src/TabForge.Avalonia/MainWindow/Transport/` | Window-level transport and playback commands |
| `Source/src/TabForge.Avalonia/Metrics/` | Window sizing, density and layout dimensions |
| `Source/src/TabForge.Avalonia/Platform/` | Score, timeline, instrument drawings and Avalonia adapters |
| `Source/src/TabForge.Avalonia/Platform/Controls/` | Reusable controls, chrome, menus and icon primitives |
| `Source/src/TabForge.Avalonia/Platform/DragDrop/` | Shared URI parsing and clip drop preview |
| `Source/src/TabForge.Avalonia/Platform/Linux/` | Linux display and X11 drag/drop integration |
| `Source/src/TabForge.Avalonia/Platform/Windows/` | Windows UI integration |
| `Source/src/TabForge.Avalonia/Playback/` | Process-wide output, engine client and tab switching policy |
| `Source/src/TabForge.Avalonia/SelfTests/` | Headless test runner, dispatch and reporting |
| `Source/src/TabForge.Avalonia/SelfTests/Architecture/` | Layering and file-size checks |
| `Source/src/TabForge.Avalonia/SelfTests/Engine/` | Engine protocol and processing checks |
| `Source/src/TabForge.Avalonia/SelfTests/Hygiene/` | Project, docs and release checks |
| `Source/src/TabForge.Avalonia/SelfTests/Release/Dialogs/` | Dialog checks |
| `Source/src/TabForge.Avalonia/SelfTests/Release/Engine/` | Release engine coverage |
| `Source/src/TabForge.Avalonia/SelfTests/Release/Fuzz/` | Malformed-input coverage |
| `Source/src/TabForge.Avalonia/SelfTests/Release/GuitarPro/` | Guitar Pro fixtures and round trips |
| `Source/src/TabForge.Avalonia/SelfTests/Release/Persistence/` | Save and recovery checks |
| `Source/src/TabForge.Avalonia/SelfTests/Release/Playback/` | Transport and playback checks |
| `Source/src/TabForge.Avalonia/SelfTests/Release/Recording/` | Recording and media checks |
| `Source/src/TabForge.Avalonia/SelfTests/Release/Settings/` | Settings checks |
| `Source/src/TabForge.Avalonia/Settings/` | Saved values applied to the host and shared views |
| `Source/src/TabForge.Avalonia/Shell/` | Window sizing, startup and OS integration |
| `Source/src/TabForge.Avalonia/Shell/Win32/` | Windows hooks and native editor integration |
| `Source/src/TabForge.Avalonia/Transport/` | Per-document playback session, frame clock, routing and events |
| `Source/src/TabForge.Avalonia/Views/` | Shared dialogs, arrangement composition and UI areas awaiting a feature owner |
| `Source/src/TabForge.Avalonia/Views/Articulations/` | Articulation editor controls |
| `Source/src/TabForge.Avalonia/Views/Builtin/` | Shared built-in effect view controls |
| `Source/src/TabForge.Avalonia/Views/Builtin/Compressor/` | Compressor editor |
| `Source/src/TabForge.Avalonia/Views/Builtin/Delay/` | Delay editor |
| `Source/src/TabForge.Avalonia/Views/Builtin/Eq/` | Equalizer editor |
| `Source/src/TabForge.Avalonia/Views/Builtin/Gate/` | Gate editor |
| `Source/src/TabForge.Avalonia/Views/Builtin/Limiter/` | Limiter editor |
| `Source/src/TabForge.Avalonia/Views/Dialogs/` | Reusable dialogs and prompt infrastructure |
| `Source/src/TabForge.Avalonia/Views/Dock/` | Pane factories, controller and drag/drop |
| `Source/src/TabForge.Avalonia/Views/Fx/` | FX chain UI and preset integration |
| `Source/src/TabForge.Avalonia/Views/Fx/ActiveOn/` | Conditional plug-in activation UI |
| `Source/src/TabForge.Avalonia/Views/Meters/` | Shared metering UI and tick registration |
| `Source/src/TabForge.Avalonia/Views/Midi/` | MIDI controls and processor editing |
| `Source/src/TabForge.Avalonia/Views/NoteMaps/` | Note and instrument mapping UI |
| `Source/src/TabForge.Avalonia/Views/PianoRoll/` | Grid, rulers, keyboard, lanes and edit gestures |
| `Source/src/TabForge.Avalonia/Views/Presets/` | Preset manager, catalogue UI and drag/drop |
| `Source/src/TabForge.Avalonia/Views/Scales/` | Scale selection and shared panel hosts |
| `Source/src/TabForge.Avalonia/Views/TransportPopups/` | Loop, count-in, metronome and transport popups |

### TabForge.Core

| Folder | Owner |
| --- | --- |
| `Source/src/TabForge.Core/Audio/` | Engine client, routing, mixing rules and shared MIDI output |
| `Source/src/TabForge.Core/Audio/ActiveOn/` | Live plug-in activation rules |
| `Source/src/TabForge.Core/Audio/Metering/` | Shared input and master meter scales and settings |
| `Source/src/TabForge.Core/Autosave/` | Recovery data, scheduling rules and cleanup |
| `Source/src/TabForge.Core/Capture/` | Framework-neutral capture contracts |
| `Source/src/TabForge.Core/Controllers/` | Document/score editing controllers |
| `Source/src/TabForge.Core/Diagnostics/` | Diagnostics ports and probes |
| `Source/src/TabForge.Core/Docking/` | Dock data and pane catalogue |
| `Source/src/TabForge.Core/Documents/` | Song lifetime, edits, undo and per-document state |
| `Source/src/TabForge.Core/Features/Band/` | Band rules and Preferences slot |
| `Source/src/TabForge.Core/Features/DrumsToTab/` | Audio to drum tab: mix detection, drum separation (ONNX Runtime, Windows), hit finding, tempo, bars and note values with small built-in networks; the song edit (DrumImport) |
| `Source/src/TabForge.Core/Features/Help/` | Help document model and search |
| `Source/src/TabForge.Core/Features/KeyboardMode/` | Practice timing, judging, geometry and settings |
| `Source/src/TabForge.Core/Features/KeyboardMode/Hands/` | Left/right hand assignment |
| `Source/src/TabForge.Core/Features/LeftStrip/` | Quick strip and Composer state |
| `Source/src/TabForge.Core/Features/LiveInput/` | Monitor session, MIDI routing, peak hold and tuner rules |
| `Source/src/TabForge.Core/Features/Lyrics/` | Lyrics operations |
| `Source/src/TabForge.Core/Features/Recording/Model/` | Recorded takes and take-group edits |
| `Source/src/TabForge.Core/Features/Recording/Rules/` | Record lifecycle, loop passes and MIDI take conversion |
| `Source/src/TabForge.Core/Features/TuxGuitar/` | TuxGuitar format import and export |
| `Source/src/TabForge.Core/Features/Video/` | Capture, timing, encoding, export and settings |
| `Source/src/TabForge.Core/Menus/` | Framework-neutral menu rows and command IDs |
| `Source/src/TabForge.Core/Models/` | Song, notation, clips, settings values and mixer data |
| `Source/src/TabForge.Core/Platform/` | UI, drawing and OS abstraction ports |
| `Source/src/TabForge.Core/Platform/Contracts/` | Platform-facing service contracts |
| `Source/src/TabForge.Core/Platform/Controls/` | Shared control sizing and rules |
| `Source/src/TabForge.Core/Platform/Portable/` | Non-Windows implementations |
| `Source/src/TabForge.Core/Platform/Testing/` | Test adapter ports |
| `Source/src/TabForge.Core/Platform/Theme/` | Palette, style tokens and theme data |
| `Source/src/TabForge.Core/Platform/Windows/` | Windows-specific implementations and COM |
| `Source/src/TabForge.Core/Playback/` | Compiler, performed timeline, scheduler and MIDI routing capabilities |
| `Source/src/TabForge.Core/Playback/Articulations/` | Played note and technique transforms |
| `Source/src/TabForge.Core/Playback/Models/` | Compiled timeline and clock data |
| `Source/src/TabForge.Core/Plugins/` | Plug-in catalogue, scanning, trust and state |
| `Source/src/TabForge.Core/Plugins/ActiveOn/` | Plug-in activation data |
| `Source/src/TabForge.Core/Ports/` | Framework-neutral host interfaces |
| `Source/src/TabForge.Core/Presenters/` | Shared view state, rules and commands |
| `Source/src/TabForge.Core/Presenters/PianoRoll/` | Piano roll editing, layout and data projections |
| `Source/src/TabForge.Core/Presets/` | Preset stores, groups and catalogue |
| `Source/src/TabForge.Core/Presets/FullDemoSong/` | Built-in demo song |
| `Source/src/TabForge.Core/Rendering/` | Offline render orchestration |
| `Source/src/TabForge.Core/Score/` | Notation layout and rendering |
| `Source/src/TabForge.Core/Score/Editing/` | Score edit rules and handlers |
| `Source/src/TabForge.Core/Score/Effects/` | Effect-specific notation editing |
| `Source/src/TabForge.Core/Services/App/` | Settings-independent application services and tutorial parsing |
| `Source/src/TabForge.Core/Services/Audio/` | Import and audio-file rules |
| `Source/src/TabForge.Core/Services/Bars/` | Written bar operations |
| `Source/src/TabForge.Core/Services/Clips/` | Clip editing and lane rules |
| `Source/src/TabForge.Core/Services/Composer/` | Composer domain operations |
| `Source/src/TabForge.Core/Services/Editing/` | Selections, clipboard and edit flow |
| `Source/src/TabForge.Core/Services/Export/` | Format writing and export dispatch |
| `Source/src/TabForge.Core/Services/Export/LegacyGp/` | Guitar Pro legacy formats |
| `Source/src/TabForge.Core/Services/Features/` | Settings contribution and composition contracts |
| `Source/src/TabForge.Core/Services/Files/` | Input limits, path policy and safe writes |
| `Source/src/TabForge.Core/Services/Fingering/` | String and fret choice for pitch-only notes; names nothing else in TabForge (its track adapter `TrackFingering` lives in Services/Midi) |
| `Source/src/TabForge.Core/Services/Hotkeys/` | Command key catalogue and bindings |
| `Source/src/TabForge.Core/Services/Import/` | File routes and format readers |
| `Source/src/TabForge.Core/Services/Import/Pdf/` | Tab PDF reader (File > Import > PDF, in the import worker); shares the Import namespace |
| `Source/src/TabForge.Core/Services/Import/Pdf/Net/` | The sheet reader: three small networks (`Models/sheet-*.onnx`, run by ONNX Runtime) and the rules around them |
| `Source/src/TabForge.Core/Services/Import/Pdf/Raster/` | Picture pages: cleanup, staff finding and the reading networks (digits, heads, rhythm, techniques, legato, denoise) |
| `Source/src/TabForge.Core/Services/Instruments/` | Sound banks, instruments and mappings |
| `Source/src/TabForge.Core/Services/Log/` | Trace routing and logging |
| `Source/src/TabForge.Core/Services/Media/` | Per-document media resolution, access and collection |
| `Source/src/TabForge.Core/Services/Midi/` | MIDI I/O and file interchange |
| `Source/src/TabForge.Core/Services/Music/` | Music theory, timing and scales |
| `Source/src/TabForge.Core/Services/Project/` | Project persistence and properties |
| `Source/src/TabForge.Core/Services/Reset/` | Coordinated reset policies |
| `Source/src/TabForge.Core/Services/Sections/` | Section markers and edit rules |
| `Source/src/TabForge.Core/Services/Settings/` | Settings schema, migrations, validation and catalogue |
| `Source/src/TabForge.Core/Services/SoundFont/` | SoundFont discovery and download |
| `Source/src/TabForge.Core/Services/Timeline/` | Timeline selection and placement rules |
| `Source/src/TabForge.Core/Services/Tracks/` | Track creation, conversion and track edits |
| `Source/src/TabForge.Core/Shell/` | Host-independent lifecycle and command-line rules |
| `Source/src/TabForge.Core/Text/` | Shared text and language resources |

## Master lists and extension points

| Need | Start here |
| --- | --- |
| Command, shortcut, menu, palette | CommandIds and TimelineMenus own shared IDs. HotkeyCatalog owns bindings. MainMenuTable owns main-menu rows. PaletteToolCatalog and ContextMenuRows reuse the registered IDs. The checkout also has a generated command map and a tool registration guide. |
| Feature module or pane | Put domain rules and views under the feature in the owning project. Add ordered registration to WindowFeatureModules. Register pane IDs and layout defaults in DockPaneTable and factories in DockPaneSetup. Use RegisterShared for one control per window. Get active document and playback through narrow providers. |
| Preferences page or setting | AppSettings owns persisted slots. Use IFeatureSettingsSource for rows, validation, page placement and defaults. CatalogComposition installs sources before settings access. Keep existing JSON names and migrations. For a new page, also register its band and layout in SettingsCatalog. |
| Note effect or MIDI processor | Extend TechniqueInfo or the processor catalogue, then update supported import, export, playback and editing. |
| Import or export format | Put format translation at the boundary, use InputLimits, leave external imports in the worker path, and preserve safe and atomic output. |
| Engine message | Add one record and Write/Read pair in EngineMessages or EngineMessageLists. Client and host share it. Preserve old readers where needed and bound all lengths. |
| Shared UI control | Check Platform/Controls, Views/Dialogs, theme tokens, draw ports and DockPaneSetup before adding another control. Reuse scale panel hosts rather than duplicating selection state. Use resize cursors on real resize grips. |
| Focused verification | Use ArrangementViewTests for arrangement composition, MainWindowMenuTests for commands, InstrumentPanelViewTests for instruments, HelpSearchTests for Help, RecordingBatchOneTests for takes, and AvaloniaPlaybackSessionTests for per-document transport. |

## State, timing and compatibility

- SongDocument owns project and per-document state. Use DocumentEdits for one undoable edit, invalidate playback only when warranted, and keep per-document media alongside the song policy. The score compiler publishes the performed timeline. Visuals follow the audible playback clock.
- Playback in the app owns process-wide audio setup. Transport owns the session for a single document. Keep preset catalogue identity shared across windows. Unsubscribe owned UI work when a window closes. Preserve recording's pre-save take commit, unsaved check, video finalisation and release order.
- A project file is bounded, validated JSON and writes atomically. A Guitar Pro file may carry a bounded compressed TabForge project entry. A clean Guitar Pro file can pair with a separate audio sidecar. AlphaTabBoundary uses the pinned patched AlphaTab build. Settings and presets keep their stored names and load older shapes through migrations.
- AudioEngine callbacks publish whole graphs and work on preallocated buffers. Keep allocation, locks, waits, disk and pipe writes off callback and capture threads. Retire replaced graphs only after the callback epoch passes. Native plug-in calls need crash breadcrumbs and isolated hosts need a bounded fallback.
- The control pipe is restricted to the current user. Shared memory and portable Wine/TCP transport are same-machine IPC. Shared blocks are fixed layouts. Windows named events and the portable signal paths have different wake-up rules.
- Recording opens capture on demand, uses a preallocated queue, and writes audio off the callback. Write silence for queue loss to preserve timing. Offline rendering preserves deterministic summation order, compensates per-chain delay and cleans partial output when it fails or is cancelled.
- Windows-specific sources are conditionally excluded from the portable target. Check both builds when moving platform files or changing global imports. Keep native provenance and [release procedures](../guides/RELEASING.md) in sync with the packages.

## Built-in networks

- Audio to drum tab and the PDF picture reader use small networks whose weights are generated files (the drum ones embedded from `Features/DrumsToTab/Networks/*.bin`, the PDF ones in `*NetWeights.cs`): never edit them by hand. They are trained by private training tools kept outside this repository: the drum ones in TinyNet format (means, scales, then two dense layers, little-endian float32), the PDF ones as int8 with a magic and a scale. The tools read Core internals through InternalsVisibleTo.
- The three sheet networks (`sheet-page.onnx`, `sheet-reader.onnx`, `sheet-words.onnx`) and the drum hit network run in ONNX Runtime and are read from the app's Models folder. Without the sheet networks the picture reader and its small networks do the whole job, so `SheetNets.Available` is checked first. The order of the reader's answers is `SheetAnswer`'s; its training tool must use the same.
- A network's input layout is defined once, in its own class (FeatureCount and the feature function); the harness calls that same code. A weights file for another layout loads as null and that stage falls back (the hit finder then finds nothing), so TestNetworksLoad fails the self-test on any mismatch. Retrain after any layout change.
- Accuracy is measured only by those tools on rendered tabs (never in the app); choose a change by its validation sets, report sealed sets once.
- Full-song drum separation ships HT-Demucs (`Models/drums-separator.onnx.br`, Brotli) on ONNX Runtime with telemetry off; TestDrumSeparatorLoads runs it from the published folder.
- The drum hits come from `Models/drums-onsets.onnx` (DrumOnsetNet, also on ONNX Runtime; toms are named by DrumTomNames). Its input is defined twice, in `DrumOnsetNet.Features` and in the private training tool: change both together. The cuts travel in the file's metadata. Without the file, DrumHitDetector's own small networks find the hits. TestDrumSeparatorLoads checks this model too.

## Built-in self-tests

The owner runs the applicable runtime checks. Headless diagnostics support the `--selftest`, `--areas`, `--only`, `--require ci` and `--timing` switches. New checks use TestX, map to AreaOf and register in SelfTest.Run. Examples use generated fixtures and write output to scratch or the requested log path.

## Open items

Help and Lyrics are the first window modules. Shell-owned feature registration remains in the composition stages. Larger UI controllers, native DSP and package compatibility require their own checks. Setup and Portable need owner-run verification, especially video capture, transparent windows, MIDI timing and release trimming.
