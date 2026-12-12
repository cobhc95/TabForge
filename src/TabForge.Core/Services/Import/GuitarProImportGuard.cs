using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using TabForge.Models;
using TabForge.Services.Files;
using TabForge.Services.Midi;

namespace TabForge.Services.Import;

// Owns: the import guard that stops a runaway import between stages and the context carrying it.
// Does not own: the conversion rules and the worker process (ImportWorker).
// Tests: TestGuitarProImportWorker.
/// <summary>
/// Cooperative limits for one score import: cancellation, a wall-clock time budget and a managed-memory
/// watermark, checked between import stages and per converted bar. The importer receives it inside its
/// <see cref="ImportContext"/>; headless tools run with a context that has no guard.
/// </summary>
/// <remarks>
/// alphaTab's parse is a single call that cannot be interrupted. The app's background import therefore runs it in a separate
/// process (<see cref="ImportWorker"/>) inside a Job Object with memory and CPU limits, killed on Cancel or at the time budget;
/// only when that process cannot start does the parse run in-process, where a stuck parse is abandoned rather than stopped.
/// </remarks>
public sealed class ImportGuard
{
    public static readonly TimeSpan DefaultTimeBudget = TimeSpan.FromSeconds(60);
    /// <summary>Growth of the managed heap during one import that aborts it (ordinary songs use a few tens of MiB).</summary>
    public const long DefaultMemoryBudgetBytes = 2L * 1024 * 1024 * 1024;

    private readonly CancellationToken _token;
    private readonly long _startTimestamp = Stopwatch.GetTimestamp();
    private readonly long _deadlineTimestamp;
    private readonly long _heapLimit;

    public TimeSpan TimeBudget { get; }
    public long MemoryBudgetBytes { get; }

    /// <summary>
    /// The time budget for importing <paramref name="path"/>: <see cref="DefaultTimeBudget"/>, and for page pictures one second more per
    /// picture (a picture file is one; a PDF's image objects are counted in its bytes, nothing is parsed), at most five minutes.
    /// Reads the file: call it off the UI thread.
    /// </summary>
    public static TimeSpan TimeBudgetFor(string path)
    {
        var extension = Path.GetExtension(path);
        if (FileTypes.IsPicture(extension)) return DefaultTimeBudget + TimeSpan.FromSeconds(1);
        if (!FileTypes.IsPdf(extension)) return DefaultTimeBudget;
        try
        {
            var pictures = PdfImageRef.Count(InputLimits.ReadBoundedBytes(path, InputLimits.MaxGuitarProFileBytes, "score file"));
            return TimeSpan.FromSeconds(Math.Min(300, DefaultTimeBudget.TotalSeconds + pictures));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Log.Trace.Error(Log.Trace.Import, "import time budget: " + ex.Message);   // the import itself reports the file
            return DefaultTimeBudget;
        }
    }
    /// <summary>The import's cancellation (the out-of-process worker's client kills the worker when it fires).</summary>
    public CancellationToken Token => _token;
    /// <summary>Time left of the budget (zero once it ran out).</summary>
    public TimeSpan Remaining => TimeSpan.FromSeconds(Math.Max(0, (_deadlineTimestamp - Stopwatch.GetTimestamp()) / (double)Stopwatch.Frequency));

    public ImportGuard(CancellationToken token, TimeSpan? timeBudget = null, long? memoryBudgetBytes = null)
    {
        _token = token;
        TimeBudget = timeBudget ?? DefaultTimeBudget;
        MemoryBudgetBytes = memoryBudgetBytes ?? DefaultMemoryBudgetBytes;
        _deadlineTimestamp = _startTimestamp + (long)(TimeBudget.TotalSeconds * Stopwatch.Frequency);
        _heapLimit = GC.GetTotalMemory(false) + MemoryBudgetBytes;
    }

    /// <summary>Throws when the import was cancelled (<see cref="OperationCanceledException"/>) or ran over its time or memory budget.</summary>
    public void Check()
    {
        _token.ThrowIfCancellationRequested();
        if (Stopwatch.GetTimestamp() > _deadlineTimestamp)
            throw new InvalidDataException($"Importing this score file took longer than {TimeBudget.TotalSeconds:0} seconds, so it was stopped.");
        if (GC.GetTotalMemory(false) > _heapLimit)
            throw new InvalidDataException("Importing this score file needed too much memory, so it was stopped.");
    }

}

/// <summary>
/// The state of one Guitar Pro import, passed down the importer's call chain: the cooperative limits of the import
/// (<see cref="Guard"/>, none for headless use), the conversion state of the file being read, and what the import reports
/// once it is done (duplicate notes merged, the embedded-project and damaged-file notices). One context serves one import
/// at a time; the importer resets the reported values when it starts.
/// </summary>
public sealed class ImportContext
{
    public ImportContext(ImportGuard? guard = null) => Guard = guard;

    /// <summary>The import's limits, or null (headless use: no budget checks).</summary>
    public ImportGuard? Guard { get; }

    /// <summary>Notes the last import skipped as duplicates (the same string/pitch merged by voices/staves).</summary>
    public int SkippedDuplicates { get; internal set; }
    /// <summary>Diagnostics: a few of the notes the last import merged as duplicates.</summary>
    public List<string> DuplicateSamples { get; } = new();
    /// <summary>The open notice when the last import found a TabForge project inside the .gp but could not use it (opened as plain Guitar Pro); otherwise null.</summary>
    public string? EmbeddedRejection { get; internal set; }
    /// <summary>The open notice when the last import found far more impossible facts than a valid file holds (see <see cref="ImportPlausibility"/>); otherwise null. The song is opened unchanged.</summary>
    public string? DamageNotice { get; internal set; }
    /// <summary>Keyswitch notes the last MIDI import kept out of the score (articulation switches in the low keyswitch range).</summary>
    public int KeyswitchNotesMoved { get; internal set; }
    /// <summary>The notice that says how many keyswitch notes were left out, or null.</summary>
    public string? KeyswitchNotice { get; internal set; }

    /// <summary>How a MIDI file's tracks are made: tab and notation tracks (default) or MIDI tracks. Set by the caller before the import.</summary>
    public MidiImportMode MidiMode { get; set; } = MidiImportMode.Tab;
    /// <summary>How a MIDI import fingers guitar and bass tab tracks; lowest fret per note unless the caller sets it before the import.</summary>
    public MidiFingering MidiFingering { get; set; } = MidiFingering.LowestFret;
    /// <summary>The tuning a MIDI import gives guitar and bass tab tracks; standard unless the caller sets it before the import.</summary>
    public MidiTuning MidiTuning { get; set; } = MidiTuning.Standard;
    /// <summary>A PDF is read from its printed pages even when it carries a TabForge song (Import PDF's "Read the printed pages instead").</summary>
    public bool PdfPagesOnly { get; set; }
    /// <summary>The report line of the last MIDI import (tracks, sections found, data a tab track cannot keep), or null.</summary>
    public string? MidiNotice { get; internal set; }
    /// <summary>The report of the last PDF import: tracks and bars read, then the bars that need review and why; null for other files.</summary>
    public string? PdfNotice { get; internal set; }
    /// <summary>What the last PDF import found besides the song (how it read the file, pages, bars to check); null for other files.</summary>
    public PdfImportFacts? PdfFacts { get; internal set; }
    /// <summary>The review items of the last PDF or picture import (track and bar, 1-based; bar 0 = the whole song or track); null for other files.</summary>
    internal IReadOnlyList<PdfReviewItem>? PdfReview { get; set; }
    /// <summary>Decodes JPEG and picture files for the PDF and picture import (the app's SkiaSharp decoder in the import worker); null = only
    /// FlateDecode page pictures can be read.</summary>
    internal IPictureDecoder? Pictures { get; init; }
    /// <summary>Pixels the pictures painted into the pages of the PDF being read may still decode, shared by all its pages (a field: pages are
    /// painted in parallel and count with Interlocked); the PDF import sets it when it starts.</summary>
    internal long PicturePixelsLeft = InputLimits.MaxPdfImagePixelsInAll;
    /// <summary>The open notice when a TuxGuitar import approximated or dropped file data (null when nothing was lost).</summary>
    public string? TuxGuitarNotice { get; internal set; }

    /// <summary>True while a Guitar Pro 3-5 file is read (alphaTab names its tremolo speeds one step off there).</summary>
    internal bool Gp3To5 { get; set; }
    /// <summary>True while a Guitar Pro 3 or 4 file is read (alphaTab reports a heavy accent there that TuxGuitar and the file flags do not have).</summary>
    internal bool Gp3To4 { get; set; }
    /// <summary>Mix-table transitions and all-tracks flags alphaTab drops, found in the raw bytes of the file being read.</summary>
    internal Dictionary<object, GuitarProMixTableScanner.RawMix>? RawMixes { get; set; }

    /// <summary>The 64 mixer channels of the Guitar Pro 3-5 file being read (chorus and reverb live only there), or null.</summary>
    internal GuitarProChannelBlock.Entry[]? ChannelBlock { get; set; }

    /// <summary>Throws when the import was cancelled or ran over its time or memory budget (cheap: a token read, a timestamp and a heap counter).</summary>
    public void Check() => Guard?.Check();

    /// <summary>Adds the embedded-project and damaged-file notices of the last import, in that order.</summary>
    public void AddNoticesTo(List<string> notices)
    {
        if (EmbeddedRejection is { } rejected) notices.Add(rejected);
        if (DamageNotice is { } damaged) notices.Add(damaged);
        if (KeyswitchNotice is { } keyswitches) notices.Add(keyswitches);
        if (MidiNotice is { } midi) notices.Add(midi);
        if (TuxGuitarNotice is { } tux) notices.Add(tux);
        if (PdfNotice is { } pdf) notices.Add(pdf);
        if (PdfFacts is { } facts) notices.Add(facts.ToNotice());
    }
}

/// <summary>
/// Checks run on the raw bytes before alphaTab parses them: the container of a zip-based score file is inflated with
/// hard caps, a GPX (BCFZ) declares its unpacked size up front, and a Guitar Pro 3-5 header must look like one.
/// </summary>
public static class GuitarProPreParse
{
    public const int MaxZipEntries = 1_024;
    /// <summary>One unpacked entry: the score XML or an embedded audio asset (stored, so never above the file cap).</summary>
    public const long MaxZipEntryBytes = InputLimits.MaxGuitarProFileBytes;
    public const long MaxZipTotalBytes = 2 * InputLimits.MaxGuitarProFileBytes;
    /// <summary>Unpacked size a GPX (BCFZ) may declare; alphaTab stops decompressing at the declared size.</summary>
    public const long MaxGpxUnpackedBytes = 2 * InputLimits.MaxGuitarProFileBytes;

    private static readonly byte[] Gp3To5Signature = System.Text.Encoding.ASCII.GetBytes("FICHIER GUITAR PRO v");

    /// <summary>
    /// Inflates one deflated entry of a zip container; an entry that unpacks past <see cref="MaxZipEntryBytes"/> throws
    /// <see cref="InvalidDataException"/>, so a zip bomb cannot exhaust memory. The declared size is not trusted: the count is of what unpacks.
    /// </summary>
    public static byte[] InflateEntry(byte[] zip, int start, int length)
    {
        using var inflate = new DeflateStream(new MemoryStream(zip, start, length, writable: false), CompressionMode.Decompress);
        using var output = new MemoryStream();
        var chunk = new byte[64 * 1024];
        int read;
        while ((read = inflate.Read(chunk, 0, chunk.Length)) > 0)
        {
            if (output.Length + read > MaxZipEntryBytes) throw new InvalidDataException("A zip entry unpacks to more than the per-file limit.");
            output.Write(chunk, 0, read);
        }
        return output.ToArray();
    }

    /// <summary>Throws <see cref="InvalidDataException"/> when the file must not reach the parser.</summary>
    public static void Validate(byte[] data, ImportContext? context = null)
    {
        if (HasZipSignature(data)) { ValidateZip(data, context); return; }
        if (data.Length >= 4 && data[0] == (byte)'B' && data[1] == (byte)'C' && data[2] == (byte)'F' && data[3] == (byte)'Z') { ValidateGpx(data); return; }
        RefuseGuitarPro1And2(data);
        ValidateGp3To5Header(data);
    }

    /// <summary>The message for a Guitar Pro 1 or 2 file (often renamed .gp3 / .gp4), whose format the score reader does not have.</summary>
    public const string Gp1And2NotSupportedMessage = "This is a Guitar Pro 1 or 2 file, an older format TabForge can't read. Open it in Guitar Pro and save it as .gp5, then open that here.";

    /// <summary>Guitar Pro 1 and 2 headers ("FICHIER GUITARE PRO v1.xx", "FICHIER GUITAR PRO v2.xx") get their own clear refusal instead of a damaged-header one.</summary>
    private static void RefuseGuitarPro1And2(byte[] data)
    {
        if (data.Length < 2 + 22) return;
        var header = data.AsSpan(1);
        if (header.StartsWith("FICHIER GUITARE PRO v1"u8) || header.StartsWith("FICHIER GUITARE PRO v2"u8) ||
            header.StartsWith("FICHIER GUITAR PRO v1"u8) || header.StartsWith("FICHIER GUITAR PRO v2"u8))
            throw new InvalidDataException(Gp1And2NotSupportedMessage);
    }

    /// <summary>True when the bytes open with a zip local-file signature (PK 03 04): the one test that decides a container is a zip.</summary>
    public static bool HasZipSignature(byte[] data) => data.Length >= 4 && data[0] == (byte)'P' && data[1] == (byte)'K' && data[2] == 3 && data[3] == 4;

    /// <summary>Reads the end-of-central-directory record and throws <see cref="InvalidDataException"/> for a missing directory, zip64 or too many entries; nothing is inflated.</summary>
    public static void ValidateZipDirectory(byte[] data)
    {
        // The end-of-central-directory record gives the entry count without building any entry objects.
        var eocd = -1;
        for (var i = data.Length - 22; i >= Math.Max(0, data.Length - 22 - 65_535); i--)
            if (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(i, 4)) == 0x06054b50) { eocd = i; break; }
        if (eocd < 0) throw new InvalidDataException("This score file is a damaged archive (no directory).");
        var entries = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(eocd + 10, 2));
        var directorySize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(eocd + 12, 4));
        if (entries == 0xFFFF || directorySize == 0xFFFFFFFF)
            throw new InvalidDataException("This score file uses an archive format (zip64) these files never need.");
        if (entries > MaxZipEntries)
            throw new InvalidDataException($"This score archive holds {entries:N0} files (the limit is {MaxZipEntries:N0}).");
    }

    private static void ValidateZip(byte[] data, ImportContext? context)
    {
        ValidateZipDirectory(data);

        // Inflate every entry into a counting sink: declared sizes can lie, the caps hold for what really unpacks.
        long total = 0;
        var chunk = new byte[64 * 1024];
        try
        {
            using var zip = new ZipArchive(new MemoryStream(data, writable: false), ZipArchiveMode.Read);
            if (zip.Entries.Count > MaxZipEntries)
                throw new InvalidDataException($"This score archive holds too many files (the limit is {MaxZipEntries:N0}).");
            foreach (var entry in zip.Entries)
            {
                context?.Check();
                if (!FilePathPolicy.IsSafeArchiveEntryName(entry.FullName)) throw new InvalidDataException("This score archive holds a file name that is not allowed.");
                if (entry.Length > MaxZipEntryBytes || total + entry.Length > MaxZipTotalBytes) throw TooLarge();
                using var stream = entry.Open();
                // alphaTab picks the view settings by file name alone, so every entry of that name is checked.
                using var viewSettings = entry.Name.Equals("PartConfiguration", StringComparison.Ordinal) ? new MemoryStream() : null;
                long entryBytes = 0;
                int read;
                while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
                {
                    entryBytes += read;
                    total += read;
                    if (entryBytes > MaxZipEntryBytes || total > MaxZipTotalBytes) throw TooLarge();
                    viewSettings?.Write(chunk, 0, read);
                }
                if (viewSettings is not null) ValidatePartConfiguration(viewSettings.GetBuffer().AsSpan(0, (int)viewSettings.Length));
            }
        }
        catch (InvalidDataException) { throw; }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
        {
            throw new InvalidDataException("This score file is a damaged archive.", ex);
        }

        static InvalidDataException TooLarge() => new(
            $"This score archive unpacks to more than the {MaxZipEntryBytes / (1024 * 1024)} MiB per file / {MaxZipTotalBytes / (1024 * 1024)} MiB total limit, so it was not opened.");
    }

    /// <summary>
    /// alphaTab reads the counts in a .gp's PartConfiguration (score views, then one byte per track view group) without a bound, and its
    /// LayoutConfiguration walks the same counts: one damaged count makes it loop for billions of steps. Every count must fit in the bytes
    /// that follow it; a count cut off by the end of the entry reads as -1 there (no loop), which is mirrored here.
    /// </summary>
    internal static void ValidatePartConfiguration(ReadOnlySpan<byte> part)
    {
        var at = 0;
        var views = ReadInt32BigEndianOrEnd(part, ref at);
        if (views > part.Length) throw DamagedViews();
        for (var v = 0; v < views; v++)
        {
            at = Math.Min(at + 1, part.Length);   // the multi-rest flag
            var groups = ReadInt32BigEndianOrEnd(part, ref at);
            if (groups > part.Length - at) throw DamagedViews();
            at += Math.Max(0, groups);
        }

        static InvalidDataException DamagedViews() => new("This score file has damaged view settings (PartConfiguration), so it was not opened.");
    }

    /// <summary>A big-endian int32 as alphaTab reads it: past the end it is -1 and the position moves to the end.</summary>
    private static int ReadInt32BigEndianOrEnd(ReadOnlySpan<byte> data, ref int at)
    {
        if (at + 4 > data.Length) { at = data.Length; return -1; }
        var value = BinaryPrimitives.ReadInt32BigEndian(data.Slice(at, 4));
        at += 4;
        return value;
    }

    private static void ValidateGpx(byte[] data)
    {
        if (data.Length < 8) throw new InvalidDataException("This .gpx file is truncated.");
        var declared = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4, 4));
        if (declared < 0 || declared > MaxGpxUnpackedBytes)
            throw new InvalidDataException($"This .gpx file declares an unpacked size above the {MaxGpxUnpackedBytes / (1024 * 1024)} MiB limit, so it was not opened.");
    }

    private static void ValidateGp3To5Header(byte[] data)
    {
        // Only a file that carries the Guitar Pro 3-5 signature right after its length byte is checked; anything else is left to the parser.
        if (data.Length < 1 + Gp3To5Signature.Length || !data.AsSpan(1, Gp3To5Signature.Length).SequenceEqual(Gp3To5Signature)) return;
        // Header: a length byte, then a 30-byte field "FICHIER GUITAR PRO vX.YY".
        var length = data[0];
        var versionAt = 1 + Gp3To5Signature.Length;
        if (length < Gp3To5Signature.Length + 4 || length > 30 || data.Length < 31 + 16 ||
            data[versionAt] is < (byte)'3' or > (byte)'5' || data[versionAt + 1] != (byte)'.')
            throw new InvalidDataException("This .gp3-.gp5 file has a damaged header, so it was not opened.");
    }
}
