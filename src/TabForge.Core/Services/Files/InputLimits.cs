using System.Text;
using TabForge.Plugins;

namespace TabForge.Services.Files;

// Owns: the size and count limits applied to every file and pasted input read.
// Does not own: the reading code and error messages.
// Tests: TestGuitarProImportWorker.
/// <summary>Small, shared resource bounds for files and model graphs accepted from disk.</summary>
public static class InputLimits
{
    // These caps are intentionally far above ordinary songs while bounding parser and object-graph growth.
    public const long MaxTforgeFileBytes = 128L * 1024 * 1024;
    public const long MaxGuitarProFileBytes = 128L * 1024 * 1024;
    public const long MaxSettingsJsonBytes = 2L * 1024 * 1024;
    /// <summary>Score clips read from the clipboard (untrusted, <see cref="ScoreClip"/>): size and count caps.</summary>
    public const int MaxClipboardBytes = 16 * 1024 * 1024;
    public const int MaxClipBars = 4_096;
    public const int MaxClipEvents = 65_536;
    public const double MaxClipSlots = MaxClipBars * (double)MaxCellsPerMeasure;
    public const int MaxJsonDepth = 64;

    public const int MaxTracks = 256;
    public const int MaxMeasuresPerTrack = 20_000;
    public const int MaxTotalMeasures = 100_000;
    public const int MaxCellsPerMeasure = 256;
    public const int MaxTotalCells = 2_000_000;
    public const int MaxVoicesPerMeasure = 8;
    public const int MaxBeatsPerMeasure = 1_024;
    public const int MaxNavigationEntriesPerMeasure = 64;
    public const int MaxNotesPerCell = 256;
    /// <summary>Notes in one MIDI (audio-track) clip; a clip holds far more notes than a beat does.</summary>
    public const int MaxNotesPerMidiClip = 200_000;
    public const int MaxNotesPerMeasure = 4_096;
    public const int MaxTotalNotes = 1_000_000;
    public const int MaxMarkers = 10_000;
    /// <summary>Tempo, time-signature or key-signature events of one MIDI file, each kind counted on its own.</summary>
    public const int MaxMidiMetaEvents = 8_192;
    /// <summary>TF1 technique markers and controller points one MIDI file may carry (each counted per track).</summary>
    public const int MaxMidiMarkers = 200_000;
    public const int MaxMidiControllerPoints = 200_000;
    public const int MaxStringsPerTrack = 16;
    /// <summary>Highest fret number a note may carry: its own limit (127), not tied to the MIDI value range.</summary>
    public const int MaxFrets = 127;
    /// <summary>PDF import (File &gt; Import &gt; PDF): pages, indirect objects, inflated bytes per stream and in all, inflated bytes per file byte,
    /// content operators and glyphs per page, form nesting and page-tree depth.</summary>
    public const int MaxPdfPages = 500;
    public const int MaxPdfObjects = 500_000;
    public const long MaxPdfStreamBytes = 64L * 1024 * 1024;
    public const long MaxPdfInflatedBytes = 512L * 1024 * 1024;
    public const int MaxPdfInflateRatio = 200;
    public const int MaxPdfOperatorsPerPage = 5_000_000;
    public const int MaxPdfGlyphsPerPage = 200_000;
    public const int MaxPdfFormNesting = 16;
    public const int MaxPdfPageTreeDepth = 64;
    /// <summary>Path points and shown characters of all pages of one PDF together (each page alone stays under the per-page caps above).</summary>
    public const long MaxPdfPathPointsInAll = 10_000_000;
    public const long MaxPdfTextCharsInAll = 5_000_000;
    /// <summary>Page pictures (picture-only PDFs and picture files): pixels of one picture and of all pictures of one file. Their own budget,
    /// outside the inflated-stream budget above (a 52-page picture PDF decodes to about 1.6 GB of RGB).</summary>
    public const long MaxPdfImagePixels = 100_000_000;
    public const long MaxPdfImagePixelsInAll = 4_000_000_000;
    public const int MaxPluginsPerTrack = 64;
    /// <summary>Largest saved plug-in state kept in a song, in base64 characters: the one system-wide contract (16 MiB raw, see PluginStateLimits).</summary>
    public const int MaxPluginStateChars = TabForge.Audio.Contracts.PluginStateLimits.MaxBase64Chars;
    public const int MaxCurvePoints = 512;
    public const int MaxTotalCurvePoints = 2_000_000;
    public const int MaxTechniquesPerNote = 64;
    public const int MaxTotalTechniques = 1_000_000;
    public const int MaxTotalStringTuningValues = 4_096;
    public const int MaxTotalPluginSlots = 16_384;
    public const int MaxTotalArticulationBindings = 100_000;

    public const int MaxTitleLength = 256;
    public const int MaxUserTextLength = 4_096;
    public const int MaxLyricsLength = 65_536;
    /// <summary>The song's notice (Guitar Pro "notices": one line per entry, often a long tabber's note; real songs reach 6,000+ characters). Same bound as lyrics.</summary>
    public const int MaxNoticeLength = 65_536;
    public const int MaxLyricsLinesPerBeat = 64;
    public const int MaxSettingsTextLength = 4_096;
    public const int MaxRecentColourLength = 64;
    public const int MaxHotkeyActionIdLength = 128;
    public const int MaxHotkeyGestureLength = 64;
    // Windows extended-length paths are bounded by 32,767 UTF-16 code units.
    public const int MaxPathLength = 32_767;

    public const int MinTempo = 20;
    public const int MaxTempo = 400;
    public const int MaxTimeSignatureNumerator = 32;
    public const int MaxTimeSignatureDenominator = 64;

    public const int MaxRecentColours = 32;
    public const int MaxHotkeyBindings = 128;
    public const int MaxWorkspaceFloatingWindows = 32;
    public const int MaxWorkspaceClosedPanels = 64;
    public const int MaxWorkspacePanelsPerNode = 32;
    public const int MaxWorkspaceNodes = 512;
    public const int MaxWorkspaceDepth = 32;
    public const int MaxVstScanEntries = 50_000;
    public const int MaxVstPlugins = 4_096;
    public const int MaxVstScanDepth = 64;
    public const long MaxDiagnosticLogBytes = 8L * 1024 * 1024;
    public const long MaxLayoutLogBytes = 256L * 1024;
    public const long MaxBundledSvgBytes = 1L * 1024 * 1024;

    public static byte[] ReadBoundedBytes(string path, long maximumBytes, string fileDescription)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new FileNotFoundException($"The selected {fileDescription} no longer exists.", path);

        // Single open (no separate File.Exists sweep): the open itself proves existence, batching the
        // Load path's two stats into one and closing the TOCTOU between Exists and Open.
        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 64 * 1024, FileOptions.SequentialScan);
        }
        catch (FileNotFoundException)
        {
            throw new FileNotFoundException($"The selected {fileDescription} no longer exists.", path);
        }
        catch (DirectoryNotFoundException ex)
        {
            throw new FileNotFoundException($"The selected {fileDescription} no longer exists.", path, ex);
        }
        using (stream)
        {
            if (stream.Length > maximumBytes)
                throw TooLarge($"The {fileDescription} exceeds the {FormatBytes(maximumBytes)} size limit.");
            if (stream.Length > int.MaxValue)
                throw new InvalidDataException($"The {fileDescription} is too large to read safely.");

            var bytes = GC.AllocateUninitializedArray<byte>((int)stream.Length);
            var offset = 0;
            while (offset < bytes.Length)
            {
                var read = stream.Read(bytes, offset, bytes.Length - offset);
                if (read == 0) throw new InvalidDataException($"The {fileDescription} was truncated while being read.");
                offset += read;
            }
            if (stream.ReadByte() != -1)
                throw new InvalidDataException($"The {fileDescription} changed while being read.");
            return bytes;
        }
    }

    public static string ReadBoundedText(string path, long maximumBytes, string fileDescription)
    {
        var bytes = ReadBoundedBytes(path, maximumBytes, fileDescription);
        try { return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes); }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException($"The {fileDescription} is not valid UTF-8 text.", ex);
        }
    }

    public static void RequireExtension(string path, string fileDescription, params string[] extensions)
    {
        var extension = Path.GetExtension(path);
        if (!extensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException($"Choose a {fileDescription} with one of these extensions: {string.Join(", ", extensions)}.");
    }

    public static bool IsValidTimeSignatureDenominator(int denominator) =>
        denominator is >= 1 and <= MaxTimeSignatureDenominator && (denominator & (denominator - 1)) == 0;

    /// <summary>A finite value clamped to the range; NaN and infinities become the fallback.</summary>
    public static double ClampFinite(double value, double minimum, double maximum, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;

    public static bool IsSafeText(string? value, int maximumLength, bool allowLineBreaks = true)
    {
        if (value is null || value.Length > maximumLength) return false;
        foreach (var character in value)
        {
            if (character == '\0') return false;
            if (char.IsControl(character) && !(allowLineBreaks && character is '\r' or '\n' or '\t')) return false;
        }
        return true;
    }

    private const string TooLargeKey = "TabForge.InputTooLarge";

    /// <summary>True for the refusal <see cref="ReadBoundedBytes"/> throws for a file over its limit (InvalidDataException is sealed, so it is marked, not subclassed);
    /// its message is the user's text.</summary>
    public static bool IsTooLarge(Exception ex) => ex.Data.Contains(TooLargeKey);

    private static InvalidDataException TooLarge(string message)
    {
        var error = new InvalidDataException(message);
        error.Data[TooLargeKey] = true;
        return error;
    }

    private static string FormatBytes(long bytes) => bytes % (1024 * 1024) == 0
        ? $"{bytes / (1024 * 1024)} MiB"
        : $"{bytes / 1024} KiB";
}
