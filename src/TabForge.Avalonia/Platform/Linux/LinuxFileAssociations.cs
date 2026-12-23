using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using TabForge.Platform;
using TabForge.Services.Files;
using Log = TabForge.Services.Log.Trace;

namespace TabForge.Avalonia.Platform.Linux;

// Owns: the Avalonia app's Linux adapter for the file-association port: the per-user application entry, its icon and the MIME types of the song files,
//   under the XDG data folder (~/.local/share), and the refresh of the desktop's databases.
// Does not own: the extensions and descriptions (Services/Files/FileAssociations.cs), when to register (Shell/FileAssociationSync.cs).
// Tests: LinuxFileAssociationsTests (in a temporary folder).
// Thread: any; each call reads or writes the files again, so the adapter holds no state.
/// <summary>
/// <see cref="IFileAssociations"/> over the freedesktop files every Linux desktop reads. Only TabForge's own files are written or removed: TabForge joins
/// "Open with", and opens a type by default only where nothing else does (no mimeapps.list entry is touched).
/// </summary>
public sealed class LinuxFileAssociations : IFileAssociations
{
    private const string EntryName = "tabforge.desktop", TypesName = "tabforge.xml", IconName = "tabforge.png";
    private const string TypePrefix = "application/x-tabforge-";

    private readonly string _data;
    private readonly bool _refresh;

    /// <param name="data">The XDG data folder.</param>
    /// <param name="refresh">False: the desktop's databases are left alone (tests).</param>
    public LinuxFileAssociations(string data, bool refresh = true) { _data = data; _refresh = refresh; }

    private string Entry => Path.Combine(_data, "applications", EntryName);
    private string Types => Path.Combine(_data, "mime", "packages", TypesName);
    private string Icon => Path.Combine(_data, "icons", "hicolor", "256x256", "apps", IconName);

    /// <summary>The program an entry must start: the AppImage file itself when TabForge runs from one (its mounted copy is gone after it exits), else <paramref name="exePath"/>.</summary>
    internal static string Program(string exePath, string? appImage) => string.IsNullOrWhiteSpace(appImage) || !Path.IsPathRooted(appImage) ? exePath : appImage;

    private static string Program(string exePath) => Program(exePath, Environment.GetEnvironmentVariable("APPIMAGE"));

    public bool IsRegistered(string exePath) => ReadOrEmpty(Entry) == EntryText(Program(exePath)) && ReadOrEmpty(Types) == TypesText();

    public void Register(string exePath)
    {
        Write(Types, TypesText());
        var icon = Path.Combine(Path.GetDirectoryName(exePath) ?? "", "..", "share", "icons", "hicolor", "256x256", "apps", IconName);   // the package's layout: usr/bin beside usr/share
        if (File.Exists(icon))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Icon)!);
            File.Copy(icon, Icon, overwrite: true);
        }
        Write(Entry, EntryText(Program(exePath)));
        Refresh();
    }

    public void Unregister()
    {
        foreach (var file in new[] { Entry, Types, Icon })
            if (File.Exists(file)) File.Delete(file);
        Refresh();
    }

    internal static string TypeOf(string extension) => TypePrefix + extension.TrimStart('.');

    internal static string EntryText(string program) => string.Join('\n',
        "[Desktop Entry]", "Type=Application", "Name=TabForge", "Comment=Guitar tab and score editor with a built-in band and audio recording",
        "Exec=" + Quoted(program) + " %F", "Icon=tabforge", "Terminal=false", "Categories=AudioVideo;Audio;Music;",
        "MimeType=" + string.Concat(FileAssociations.Extensions.Select(e => TypeOf(e) + ";")), "StartupWMClass=TabForge", "");

    // The desktop entry's own rules: a quoted argument with " ` $ \ escaped, the backslashes escaped once more as every string value, and % doubled.
    private static string Quoted(string program)
    {
        if (program.Any(char.IsControl)) throw new IOException("The program's path cannot be written to a desktop entry.");
        var text = new StringBuilder("\"");
        foreach (var c in program)
        {
            if (c is '"' or '`' or '$') text.Append("\\\\");
            else if (c == '\\') text.Append("\\\\\\");
            else if (c == '%') text.Append('%');
            text.Append(c);
        }
        return text.Append('"').ToString();
    }

    internal static string TypesText()
    {
        var text = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<mime-info xmlns=\"http://www.freedesktop.org/standards/shared-mime-info\">\n");
        foreach (var extension in FileAssociations.Extensions)
            text.Append("  <mime-type type=\"").Append(TypeOf(extension)).Append("\"><comment>").Append(SecurityElement.Escape(FileAssociations.Description(extension)))
                .Append("</comment><icon name=\"tabforge\"/><glob pattern=\"*").Append(extension).Append("\"/></mime-type>\n");
        return text.Append("</mime-info>\n").ToString();
    }

    private static string ReadOrEmpty(string file)
    {
        try { return File.Exists(file) ? File.ReadAllText(file) : ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }   // unreadable counts as not registered: registering then reports the refusal
    }

    private static void Write(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private void Refresh()
    {
        if (!_refresh) return;
        Run("update-mime-database", Path.Combine(_data, "mime"));
        Run("update-desktop-database", Path.Combine(_data, "applications"));
    }

    // Best effort: a desktop without these tools reads the files at the next sign-in.
    private static void Run(string program, string folder)
    {
        var info = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add(folder);
        try { using var process = Process.Start(info); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { Log.Error(Log.Ui, $"file associations: {program}: {ex.Message}"); }
    }
}
