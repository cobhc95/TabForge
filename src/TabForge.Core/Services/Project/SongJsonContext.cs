using System.Text.Json.Serialization;
using TabForge.Models;

namespace TabForge.Services.Project;

// Owns: the compile-time JSON metadata of the song model (.tforge, hash, undo headers, compact form), the .tfaudio file and the .gp binding record.
// Does not own: the options and their modifiers (ProjectService) or the formats, which ProjectJsonIdentityTests pins to the reflection output.
// Tests: ProjectJsonIdentityTests.
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(SongProject))]
[JsonSerializable(typeof(TrackModel))]
[JsonSerializable(typeof(MeasureModel))]
[JsonSerializable(typeof(AudioDataFile.Contents))]
[JsonSerializable(typeof(EmbeddedBinding.Record))]
internal sealed partial class SongJsonContext : JsonSerializerContext;
