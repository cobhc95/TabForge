using System.Text.Json.Serialization;

namespace TabForge.Services.Settings;

// Owns: the compile-time JSON metadata of settings.json (no reflection-emitted accessors at start-up).
// Does not own: the options (SettingsFileService) or the file format, which SettingsJsonIdentityTests pins to the reflection output.
// Tests: SettingsJsonIdentityTests.
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppJsonContext : JsonSerializerContext;
