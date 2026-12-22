using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace TabForge.Services.Import;

// Owns: note data in a Guitar Pro 6/7 score (score.gpif) that Guitar Pro tolerates and alphaTab's reader throws on, fixed before alphaTab parses it;
// in a .gp archive the repaired score is written back into a plain archive, and a locked (encrypted) Guitar Pro 8 score is refused clearly.
// Does not own: the archive limits (GuitarProPreParse runs first and has already inflated every entry within them) and the GPX container (GpxContainer).
// Tests: no dedicated test class.
/// <summary>
/// Two kinds of note in real Guitar Pro 6 files stop alphaTab from opening the whole score (seen in about 50 files of a large collection):
/// a note on string -1 (alphaTab indexes the tuning with it and throws), and a Guitar Pro 6 drum note whose element or variation is beyond
/// alphaTab's table (17 drums of 3 variations; the lookup throws). A score with leftover bytes after its closing tag is cut at that tag. Guitar Pro itself opens these files. A note on a string that does not exist
/// or drum is left out (there is nothing honest to play); a drum note with a known drum keeps it and plays that drum's plain sound (variation 0).
/// Files without either are passed through byte for byte.
/// </summary>
internal static class GpifRepair
{
    /// <summary>alphaTab's Guitar Pro 6 drum table: 17 elements (kick ... china) of 3 variations each.</summary>
    private const int DrumElements = 17, DrumVariations = 3;

    private static readonly Regex NegativeString = new(@"<Property name=""String"">\s*<String>\s*-\d+\s*</String>", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(10));
    private static readonly Regex ElementValue = new(@"<Element>\s*(-?\d+)\s*</Element>", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(10));
    private static readonly Regex VariationValue = new(@"<Variation>\s*(-?\d+)\s*</Variation>", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(10));
    private static readonly Regex NoteIdList = new(@"<Notes>([\d\s]*)</Notes>", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(10));

    /// <summary>The repaired score text, or null when nothing needed repair. <paramref name="dropped"/> notes were left out, <paramref name="clamped"/> drum notes reset to their element's plain sound.</summary>
    internal static string? RepairXml(string xml, out int dropped, out int clamped, out bool trimmed)
    {
        dropped = 0;
        clamped = 0;
        // Leftover bytes after the end of the document (Guitar Pro saved a shorter score over a longer one): not part of the score, and
        // alphaTab's XML reader refuses the whole file for them.
        trimmed = false;
        var end = xml.IndexOf("</GPIF>", StringComparison.Ordinal);
        if (end >= 0 && !xml.AsSpan(end + "</GPIF>".Length).IsWhiteSpace())
        {
            xml = xml[..(end + "</GPIF>".Length)];
            trimmed = true;
        }
        // Cheap test first: almost every file has neither marker.
        if (!xml.Contains("<String>-", StringComparison.Ordinal) && !xml.Contains("<Element>", StringComparison.Ordinal)) return trimmed ? xml : null;

        var drop = new HashSet<string>(StringComparer.Ordinal);
        var clampedCount = 0;
        // The notes are looked at in place: a score holds tens of thousands and almost none needs a change, so no note is copied to be read.
        StringBuilder? changed = null;
        var copiedTo = 0;
        for (var at = 0; NextNote(xml, at) is { } note; at = note.End)
        {
            var body = xml.AsSpan(note.BodyStart, note.BodyLength);
            if (NegativeString.IsMatch(body)) { drop.Add(note.Id); continue; }
            // A Guitar Pro 7/8 drum note names its sound by articulation, which alphaTab reads instead of the element table.
            if (body.IndexOf("\"InstrumentArticulation\"", StringComparison.Ordinal) >= 0 || body.IndexOf("<Element>", StringComparison.Ordinal) < 0) continue;
            var element = ElementValue.Match(body.ToString());
            if (!element.Success) continue;
            if (!int.TryParse(element.Groups[1].Value, out var elementIndex) || elementIndex is < 0 or >= DrumElements)
            {
                drop.Add(note.Id);
                continue;
            }
            var variation = VariationValue.Match(body.ToString());
            if (!variation.Success || (int.TryParse(variation.Groups[1].Value, out var v) && v is >= 0 and < DrumVariations)) continue;
            clampedCount++;
            changed ??= new StringBuilder(xml.Length);
            changed.Append(xml, copiedTo, note.Start - copiedTo).Append(xml[note.Start..note.End].Replace(variation.Value, "<Variation>0</Variation>", StringComparison.Ordinal));
            copiedTo = note.End;
        }
        var repaired = changed is null ? xml : changed.Append(xml, copiedTo, xml.Length - copiedTo).ToString();
        clamped = clampedCount;
        if (drop.Count > 0)
        {
            var droppedCount = 0;
            repaired = NoteIdList.Replace(repaired, match =>
            {
                var ids = match.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                var kept = ids.Where(id => !drop.Contains(id)).ToArray();
                if (kept.Length == ids.Length) return match.Value;
                droppedCount += ids.Length - kept.Length;
                return kept.Length == 0 ? "" : $"<Notes>{string.Join(' ', kept)}</Notes>";   // a beat left without notes is a rest
            });
            dropped = droppedCount;
        }
        return dropped == 0 && clamped == 0 && !trimmed ? null : repaired;
    }

    /// <summary>The next Note element with a number as its id at or after <paramref name="from"/>: its place, its id and the text between its tags.</summary>
    private static (int Start, int End, string Id, int BodyStart, int BodyLength)? NextNote(string xml, int from)
    {
        const string open = "<Note id=\"", close = "</Note>";
        while ((from = xml.IndexOf(open, from, StringComparison.Ordinal)) >= 0)
        {
            var id = from + open.Length;
            var idEnd = id;
            while (idEnd < xml.Length && char.IsDigit(xml[idEnd])) idEnd++;
            var tagEnd = idEnd > id && idEnd < xml.Length && xml[idEnd] == '"' ? xml.IndexOf('>', idEnd) : -1;
            var bodyEnd = tagEnd < 0 ? -1 : xml.IndexOf(close, tagEnd + 1, StringComparison.Ordinal);
            if (bodyEnd >= 0) return (from, bodyEnd + close.Length, xml[id..idEnd], tagEnd + 1, bodyEnd - tagEnd - 1);
            from = id;
        }
        return null;
    }

    /// <summary>Repairs score.gpif bytes; null when nothing changed.</summary>
    internal static byte[]? RepairGpif(byte[] gpif, out int dropped, out int clamped, out bool trimmed)
    {
        var text = Encoding.UTF8.GetString(gpif);
        try
        {
            return RepairXml(text, out dropped, out clamped, out trimmed) is { } repaired ? Encoding.UTF8.GetBytes(repaired) : null;
        }
        catch (RegexMatchTimeoutException)
        {
            // A score too tangled to scan in time goes to alphaTab unrepaired rather than failing the import here.
            dropped = clamped = 0;
            trimmed = false;
            return null;
        }
    }

    /// <summary>The status-line fragment for what <see cref="RepairXml"/> changed, or null.</summary>
    internal static string? Notice(int dropped, int clamped, bool trimmed)
    {
        var parts = new List<string>();
        if (trimmed) parts.Add("leftover data after the end of the score was ignored");
        if (dropped > 0) parts.Add($"{dropped:N0} {(dropped == 1 ? "note" : "notes")} on a string or drum that does not exist {(dropped == 1 ? "was" : "were")} left out");
        if (clamped > 0) parts.Add($"{clamped:N0} drum {(clamped == 1 ? "note" : "notes")} with an unknown sound variant {(clamped == 1 ? "plays its drum's" : "play their drum's")} plain sound");
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    /// <summary>
    /// A .gp archive (zip), already checked by <see cref="GuitarProPreParse"/>: returned unchanged unless its score needs <see cref="RepairXml"/>;
    /// then the same entries are written into a plain archive with the repaired score. <paramref name="notice"/> says what the repair changed.
    /// A score locked by its author (encrypted) is refused with <see cref="LockedMessage"/>.
    /// </summary>
    internal static byte[] PrepareZip(byte[] data, out string? notice)
    {
        notice = null;
        if (!GuitarProPreParse.HasZipSignature(data)) return data;
        try
        {
            using var zip = new ZipArchive(new MemoryStream(data, writable: false), ZipArchiveMode.Read);
            byte[]? repairedScore = null;
            ZipArchiveEntry? scoreEntry = null;
            int dropped = 0, clamped = 0;
            var trimmed = false;
            foreach (var entry in zip.Entries)
            {
                if (!entry.FullName.EndsWith("score.gpif", StringComparison.OrdinalIgnoreCase)) continue;
                scoreEntry = entry;
                var score = ReadAll(entry);
                if (IsLocked(zip, score)) throw new InvalidDataException(LockedMessage);
                repairedScore = RepairGpif(score, out dropped, out clamped, out trimmed);
                break;
            }
            if (repairedScore is null) return data;

            using var output = new MemoryStream();
            using (var rebuilt = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var entry in zip.Entries)
                {
                    var copy = rebuilt.CreateEntry(entry.FullName, entry.FullName.EndsWith('/') ? CompressionLevel.NoCompression : CompressionLevel.Fastest);   // read back at once: speed over size
                    if (entry.FullName.EndsWith('/')) continue;
                    using var target = copy.Open();
                    if (ReferenceEquals(entry, scoreEntry)) target.Write(repairedScore);
                    else { using var source = entry.Open(); source.CopyTo(target); }
                }
            }
            notice = Notice(dropped, clamped, trimmed);
            return output.ToArray();
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
        {
            return data;   // left as it was: alphaTab gives its own answer for an archive this cannot rewrite
        }
    }

    /// <summary>The refusal for a Guitar Pro 8 file locked by its author: its score is encrypted.</summary>
    internal const string LockedMessage = "This .gp file is locked by its author: its score is encrypted, so TabForge can't read it.";

    /// <summary>A locked Guitar Pro 8 file carries an "editLocked" entry and a score that is not XML (encrypted).</summary>
    private static bool IsLocked(ZipArchive zip, byte[] score)
    {
        if (!zip.Entries.Any(e => e.FullName.Equals("editLocked", StringComparison.Ordinal))) return false;
        var text = score.AsSpan();
        if (text.Length >= 3 && text[0] == 0xEF && text[1] == 0xBB && text[2] == 0xBF) text = text[3..];
        text = text.TrimStart(" \t\r\n"u8);
        return !text.StartsWith("<"u8);
    }

    private static byte[] ReadAll(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var buffer = new MemoryStream((int)Math.Clamp(entry.Length, 0, GuitarProPreParse.MaxZipEntryBytes));
        stream.CopyTo(buffer);   // within the per-entry limit: GuitarProPreParse inflated every entry against it before this runs
        return buffer.ToArray();
    }

}
