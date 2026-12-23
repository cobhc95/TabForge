using System.IO;
using System.Linq;
using System.Xml.Linq;
using TabForge.Avalonia.Platform.Linux;
using TabForge.Services.Files;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the Linux file associations written to a temporary XDG data folder: registered, recognised, moved with the program, removed; the entry's quoting.
public class LinuxFileAssociationsTests
{
    [Fact]
    public void RegisteringWritesTheEntryAndTheTypesAndRemovingLeavesNothing()
    {
        var data = Directory.CreateTempSubdirectory("tabforge-xdg-").FullName;
        try
        {
            var associations = new LinuxFileAssociations(data, refresh: false);
            Assert.False(associations.IsRegistered("/opt/TabForge/TabForge"));
            associations.Register("/opt/TabForge/TabForge");
            Assert.True(associations.IsRegistered("/opt/TabForge/TabForge"));
            Assert.False(associations.IsRegistered("/home/a/TabForge"));   // moved: registered again at the next start
            Assert.Equal(2, Directory.GetFiles(data, "*", SearchOption.AllDirectories).Length);
            associations.Unregister();
            Assert.Empty(Directory.GetFiles(data, "*", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(data, true); }
    }

    [Fact]
    public void EveryExtensionHasATypeThatTheEntryNames()
    {
        var types = XDocument.Parse(LinuxFileAssociations.TypesText()).Root!.Elements().ToArray();
        Assert.Equal(FileAssociations.Extensions.Select(e => "*" + e), types.Select(t => t.Elements().Single(e => e.Name.LocalName == "glob").Attribute("pattern")!.Value));
        var entry = LinuxFileAssociations.EntryText("/opt/TabForge/TabForge");
        Assert.All(types, t => Assert.Contains(t.Attribute("type")!.Value + ";", entry));
    }

    [Theory]
    [InlineData("/opt/Tab Forge/TabForge", "Exec=\"/opt/Tab Forge/TabForge\" %F")]
    [InlineData("/opt/50%/TabForge", "Exec=\"/opt/50%%/TabForge\" %F")]
    [InlineData("/opt/a$b/TabForge", "Exec=\"/opt/a\\\\$b/TabForge\" %F")]
    [InlineData("/opt/a\"b/TabForge", "Exec=\"/opt/a\\\\\"b/TabForge\" %F")]
    [InlineData("/opt/a\\b/TabForge", "Exec=\"/opt/a\\\\\\\\b/TabForge\" %F")]
    public void TheProgramIsQuotedByTheDesktopEntryRules(string program, string line) =>
        Assert.Contains(line, LinuxFileAssociations.EntryText(program).Split('\n'));

    [Theory]
    [InlineData(null, "/tmp/.mount_x/usr/bin/TabForge")]
    [InlineData("/home/a/TabForge.AppImage", "/home/a/TabForge.AppImage")]
    [InlineData("TabForge.AppImage", "/tmp/.mount_x/usr/bin/TabForge")]
    public void AnAppImageRegistersItsOwnFile(string? appImage, string expected) =>
        Assert.Equal(expected, LinuxFileAssociations.Program("/tmp/.mount_x/usr/bin/TabForge", appImage));
}
