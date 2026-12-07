using TabForge.Audio.Contracts.Platform;
using TabForge.Platform.Theme;

namespace TabForge.Services.Settings;

// Owns: what Preferences shows differently on macOS: the Windows-only rows it leaves out (file association, ASIO, Windows volume and
//       Windows MIDI), the font choice's system-neutral label, the Mac wording of a few descriptions and page subtitles, and Cmd / Finder
//       for Ctrl / Explorer in every title and description (PlatformWords). Windows and Linux get the catalogue exactly as written.
// Does not own: the rows themselves (the other SettingsCatalog parts) or the stored values.
// Tests: MacWordingTests.
public static partial class SettingsCatalog
{
    /// <summary>True for a row that does nothing on <paramref name="os"/> and is left out of Preferences there (macOS only).</summary>
    internal static bool HiddenOn(HostOs os, string key) => os == HostOs.MacOS && key is "general.associate" or "vst.asio.configure" or "vst.asio.out"
        or "vst.asio.outlast" or "vst.asio.inputs" or "vst.asio.infirst" or "vst.asio.oneinput" or "vst.followvolume" or "vst.winmidilatency";

    /// <summary>The page's subtitle on <paramref name="os"/>: a Mac has no Windows file association and no ASIO inputs.</summary>
    public static string Subtitle(string category, HostOs os) => os != HostOs.MacOS ? SubtitleOf(category) : category switch
    {
        Files => "Opening and saving, autosave and recovery, linked audio folders",
        Recording => "Input device and the recording offset",
        _ => SubtitleOf(category),
    };

    /// <summary>A shown title or description on <paramref name="os"/>: on macOS the row's Windows sentence is reworded, then Ctrl and Explorer read Cmd and Finder.</summary>
    internal static string Worded(string key, string text, HostOs os)
    {
        if (os != HostOs.MacOS) return text;
        if (MacSentence(key) is var (windows, mac)) text = text.Replace(windows, mac, StringComparison.Ordinal);
        return PlatformWords.For(text, os);
    }

    /// <summary>The Windows sentence of a row's description and its Mac wording (each must occur in the row's text; MacWordingTests checks it).</summary>
    internal static (string Windows, string Mac)? MacSentence(string key) => key switch
    {
        "appearance.thememode" => ("System follows Windows.", "System follows macOS."),
        "appearance.fontsource" => ("Windows uses Segoe UI and Consolas.", "System fonts asks for Segoe UI and Consolas and lets macOS use its own fonts where they are not installed."),
        "vst.driver" => ("Exclusive WASAPI and ASIO give the least delay; DirectSound is the slow fallback.", "On a Mac this is the system's own audio (Core Audio)."),
        "vst.device" => ("For ASIO: the installed driver to use. Otherwise Windows default follows your Windows sound settings.",
            "System default follows the output chosen in System Settings > Sound."),
        "vst.input" => (" (WASAPI, DirectSound). With ASIO the recording comes through the ASIO driver instead.", ". System default follows the input chosen in System Settings > Sound."),
        "vst.soundengine" => ("Windows GM is the Microsoft GS Wavetable bank of Windows, built in with no download. ", ""),
        "vst.isolate" => ("with your Windows permissions", "with your macOS account's permissions"),
        _ => null,
    };

    /// <summary>The rows Preferences shows on <paramref name="os"/>: on macOS without the Windows-only rows, and with the font choice labelled for the Mac.</summary>
    private static List<SettingDescriptor> ForOs(List<SettingDescriptor> list, AppearanceSettings a, HostOs os)
    {
        if (os != HostOs.MacOS) return list;
        list.RemoveAll(d => HiddenOn(os, d.Key));
        var font = list.FindIndex(d => d.Key == "appearance.fontsource");
        if (font >= 0)
        {
            var d = list[font];
            list[font] = Choice(d.Category, d.Group, d.Key, d.Title, v => a.FontSource = FontProvider.SourceOf(v), () => FontProvider.ChoiceOf(a.FontSource, os),
                FontProvider.SourceChoicesFor(os), d.Description, string.Join(' ', d.Keywords) + " system");
        }
        return list;
    }
}
