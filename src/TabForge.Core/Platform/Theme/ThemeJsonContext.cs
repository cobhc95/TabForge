using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace TabForge.Platform.Theme;

// Owns: the compile-time JSON metadata of the theme's look and palette tables (kept here: the platform layer does not name Services).
// Does not own: the table files or their reading (LookTable, Palette), pinned to the reflection output by SettingsJsonIdentityTests.
// Tests: SettingsJsonIdentityTests.
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(List<Look>))]
[JsonSerializable(typeof(List<PaletteEntry>))]
internal sealed partial class ThemeJsonContext : JsonSerializerContext;
