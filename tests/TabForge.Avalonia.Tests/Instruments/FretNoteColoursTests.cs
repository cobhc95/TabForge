using System.Linq;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Platform.Controls;
using TabForge.Avalonia.Views;
using TabForge.Platform;
using TabForge.Platform.Theme;
using TabForge.Services.Settings;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the fretboard note colours: the defaults are the theme colours at the role's opacity (now 100%, next 60%, upcoming 50%), a
///   picked default is stored as empty, the dot style falls back to Fill, an older settings file without the keys loads with the defaults, the
///   panel look carries a picked colour and the Ring style, and the Fretboard settings card offers the shared colour button for each role,
///   Reset colours and the dot style, and the Preferences rows reset to the defaults, keep an unchanged colour empty and are found by search.
/// Does not own: the drawing of the dots (FretboardPlaybackMarkerTests) or the colour popup (ColourButtonTests).
/// Tests: FretNoteColours, FretboardSettingsBinding.Look, FretboardSettingsWindow's Note colours card.
/// </summary>
public class FretNoteColoursTests
{
    [Theory]
    [InlineData(FretNoteRole.Now, false, "InstrumentCurrent", "")]
    [InlineData(FretNoteRole.Now, true, "FretNow", "")]
    [InlineData(FretNoteRole.Next, false, "InstrumentNext", "99")]        // 60%
    [InlineData(FretNoteRole.Upcoming, true, "InstrumentAccent", "80")]   // 50%
    public void TheDefaultsAreTheThemeColoursAtTheRolesOpacity(FretNoteRole role, bool light, string key, string opacity) =>
        Assert.Equal("#" + opacity + Palette.Hex(key, light)[1..], FretNoteColours.DefaultHex(role, light), ignoreCase: true);

    [Fact]
    public void ANumberOnASeeThroughDotIsInkedForTheWoodUnderIt()
    {
        UiColor InkOver(string wood)
        {
            var tone = FretboardStyles.WoodLightness(wood);
            var dot = AvaloniaPalette.Get("InstrumentAccent", light: true) with { A = 128 };
            return ThemeColours.InkOn(FretboardPlaybackMarkers.Over(dot, new UiColor(255, tone, tone, tone)));
        }
        Assert.Equal(ThemeColours.InkLight, InkOver("Dark rosewood"));   // also in the light theme, whose own board colour is pale
        Assert.Equal(ThemeColours.InkDark, InkOver("Birdseye maple"));
    }

    [Fact]
    public void APickedDefaultOrNonColourIsStoredEmptyAndAnOwnColourAsHex()
    {
        Assert.Equal("", FretNoteColours.Stored(FretNoteRole.Next, FretNoteColours.DefaultHex(FretNoteRole.Next, light: true)));
        Assert.Equal("", FretNoteColours.Stored(FretNoteRole.Next, "Amber"));
        Assert.Equal("#FF0080", FretNoteColours.Stored(FretNoteRole.Next, "#ff0080"));
        var editing = new EditingSettings();
        FretNoteColours.Set(editing, FretNoteRole.Upcoming, "#123456");
        Assert.Equal("#123456", editing.FretUpcomingColour);
        Assert.Equal("#123456", FretNoteColours.Shown(FretNoteRole.Upcoming, editing.FretUpcomingColour, light: false));
        Assert.Equal(FretNoteColours.DefaultHex(FretNoteRole.Now, false), FretNoteColours.Shown(FretNoteRole.Now, editing.FretNowColour, light: false));
    }

    [Fact]
    public void AnOlderFileLoadsWithTheDefaultsAndAStrangeDotStyleBecomesFill()
    {
        var editing = JsonSerializer.Deserialize<EditingSettings>("{\"FretMarkerSizePercent\":90}")!;
        Assert.Equal(("", "", "", FretNoteColours.Fill), (editing.FretNowColour, editing.FretNextColour, editing.FretUpcomingColour, editing.FretDotStyle));
        var settings = new AppSettings();
        settings.Editing.FretDotStyle = "Square";
        settings.Editing.FretNowColour = "green";
        SettingsValidator.Normalize(settings);
        Assert.Equal(FretNoteColours.Fill, settings.Editing.FretDotStyle);
        Assert.Equal("", settings.Editing.FretNowColour);
    }

    [Fact]
    public void ThePanelLookCarriesAPickedColourAndTheRingStyle()
    {
        var settings = new AppSettings();
        Assert.False(FretboardSettingsBinding.Look.From(settings).HasNoteColours);
        settings.Editing.FretNextColour = "#102030";
        settings.Editing.FretDotStyle = FretNoteColours.Ring;
        var look = FretboardSettingsBinding.Look.From(settings);
        Assert.Equal(new TabForge.Platform.UiColor(255, 0x10, 0x20, 0x30), look.NextColour);
        Assert.Null(look.NowColour);
        Assert.True(look.RingDots);
    }

    [Fact]
    public void ThePreferencesRowsResetToTheDefaultsAndLeaveAnUnchangedColourEmpty()
    {
        var settings = new AppSettings();
        settings.Editing.FretNowColour = "#112233";
        settings.Editing.FretDotStyle = FretNoteColours.Ring;
        var rows = SettingsCatalog.Build(settings).ToDictionary(r => r.Key);
        var defaults = SettingsCatalog.Build(new AppSettings()).ToDictionary(r => r.Key);
        var keys = FretNoteColours.Roles.Select(FretNoteColours.SettingKey).Append("fretboard.dotstyle").ToArray();
        Assert.All(keys, key => Assert.Equal((SettingsCatalog.Fretboard, "Appearance"), (rows[key].Category, rows[key].Group)));
        Assert.Equal(FretNoteColours.ThemeDefault, rows[FretNoteColours.SettingKey(FretNoteRole.Next)].Get());
        foreach (var key in keys) rows[key].Set(defaults[key].Get());   // what Reset page and Reset all do
        Assert.Equal(("", "", "", FretNoteColours.Fill), (settings.Editing.FretNowColour, settings.Editing.FretNextColour, settings.Editing.FretUpcomingColour, settings.Editing.FretDotStyle));
        rows[FretNoteColours.SettingKey(FretNoteRole.Upcoming)].Set(FretNoteColours.DefaultHex(FretNoteRole.Upcoming, light: true));   // the picker's Default
        Assert.Equal("", settings.Editing.FretUpcomingColour);
        rows[FretNoteColours.SettingKey(FretNoteRole.Upcoming)].Set("#ff0080");
        Assert.Equal("#FF0080", settings.Editing.FretUpcomingColour);
        var registry = SettingsCatalog.Registry(rows.Values, settings.Hotkeys);
        foreach (var (query, key) in new[] { ("now note colour", FretNoteColours.SettingKey(FretNoteRole.Now)), ("legend colour", FretNoteColours.SettingKey(FretNoteRole.Next)), ("dot style", "fretboard.dotstyle"), ("ring", "fretboard.dotstyle") })
            Assert.True(SettingsCatalog.Matches(registry.Single(e => e.Id == key), query), $"\"{query}\" does not find {key}");
    }

    [AvaloniaFact]
    public void TheCardOffersAColourButtonPerRoleResetColoursAndTheDotStyle()
    {
        var settings = new AppSettings();
        settings.Editing.FretNowColour = "#112233";
        var window = new FretboardSettingsWindow(settings, () => { }, () => { });
        window.Select(1);
        var buttons = window.GetLogicalDescendants().OfType<ColourButton>().ToList();
        Assert.Equal(new[] { "FretboardNoteColourNow", "FretboardNoteColourNext", "FretboardNoteColourUpcoming" }, buttons.Select(b => b.Name).ToArray());
        Assert.Equal("#112233", buttons[0].Value);
        Assert.Equal(global::TabForge.Avalonia.Views.Dialogs.DialogMetrics.ColourSettingWidth, buttons[0].Width);
        Assert.Single(window.GetLogicalDescendants().OfType<Control>(), c => c.Name == "FretboardDotStyleRing");
        var reset = window.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "FretboardResetNoteColours");
        reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("", settings.Editing.FretNowColour);
    }
}
