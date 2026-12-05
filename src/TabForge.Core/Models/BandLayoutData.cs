using System.Text.Json;
using System.Text.Json.Serialization;

namespace TabForge.Models;

// Owns: the Band view's saved layout for one song (which rows are shown, their order, own row heights, rows per screen), by track id.
// Does not own: the live layout (BandLayoutState) or the song's own track order.
// Tests: no dedicated test class.
/// <summary>Reads the layout; a block with wrong types reads as null (the default layout), so it can never stop a song opening.</summary>
internal sealed class TolerantBandLayoutConverter : JsonConverter<BandLayoutData?>
{
    public override BandLayoutData? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
        try { return JsonSerializer.Deserialize(document.RootElement.GetRawText(), BandLayoutJsonContext.Default.BandLayoutData); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or FormatException) { return null; } // Not logged: layout probe: null means no saved layout
    }

    public override void Write(Utf8JsonWriter writer, BandLayoutData? value, JsonSerializerOptions options)
    {
        if (value is null) writer.WriteNullValue(); else JsonSerializer.Serialize(writer, value, BandLayoutJsonContext.Default.BandLayoutData);
    }
}

/// <summary>The layout's compile-time JSON metadata with default options (the song's own options do not apply inside the converter).</summary>
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(BandLayoutData))]
internal sealed partial class BandLayoutJsonContext : JsonSerializerContext;

/// <summary>Saved with the song in .tforge and in the project embedded in a .gp. Null on the song until the Band layout is changed.</summary>
public sealed class BandLayoutData
{
    public List<Guid> Order { get; set; } = new();
    public List<Guid> Shown { get; set; } = new();
    public Dictionary<Guid, double> Heights { get; set; } = new();
    /// <summary>Tracks whose row hides its instrument.</summary>
    public List<Guid> HiddenInstruments { get; set; } = new();
    /// <summary>Rows with an instrument width of their own (pixels).</summary>
    public Dictionary<Guid, double> InstrumentWidths { get; set; } = new();
    /// <summary>0 = follow the Band view setting.</summary>
    public int RowsPerScreen { get; set; }

    /// <summary>An independent copy (a save captures the layout while the person may keep changing the live one).</summary>
    public BandLayoutData Copy() => new()
    {
        Order = new(Order), Shown = new(Shown), Heights = new(Heights), HiddenInstruments = new(HiddenInstruments),
        InstrumentWidths = new(InstrumentWidths), RowsPerScreen = RowsPerScreen,
    };
}
