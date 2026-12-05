using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using TabForge.Platform.Theme;
using TabForge.Services.Settings;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: settings.json and the theme's look and palette tables read and write exactly as they did on reflection metadata (source-generated
/// JSON context, step A of the memory work): a default and a fully set AppSettings, the settings copy, every look and every palette entry.
/// Does not own: the settings values, their migration or validation (SettingsMigrationTests and others).
/// Tests: this class.
/// </summary>
public sealed class SettingsJsonIdentityTests
{
    private static JsonSerializerOptions Write => JsonIdentityKit.PrivateOptions(typeof(SettingsFileService), "WriteOptions");
    private static JsonSerializerOptions Read => JsonIdentityKit.PrivateOptions(typeof(SettingsFileService), "ReadOptions");
    /// <summary>The options of the settings-copy call: the source-generated context's own.</summary>
    private static JsonSerializerOptions Context => AppJsonContext.Default.Options;

    private static AppSettings FullSettings() => JsonIdentityKit.Filled(new AppSettings(), JsonIdentityKit.ReflectionCopy(Write));

    [Fact]
    public void DefaultAndFullySetSettingsWriteAndReadTheSameBytes()
    {
        var full = FullSettings();
        var reflection = JsonIdentityKit.ReflectionCopy(Write);
        Assert.NotEqual(JsonSerializer.Serialize(new AppSettings(), reflection), JsonSerializer.Serialize(full, reflection));
        Assert.NotEqual(new AppSettings().Appearance.ThemeMode, full.Appearance.ThemeMode);   // the fill reaches the categories
        foreach (var settings in new[] { new AppSettings(), full })
            JsonIdentityKit.AssertSameBytes(typeof(AppSettings), settings, Write, reflection, Read, JsonIdentityKit.ReflectionCopy(Read));
    }

    [Fact]
    public void TheSettingsContractMatchesReflectionForEveryType()
    {
        JsonIdentityKit.AssertSameMetadata(typeof(AppSettings), Write, JsonIdentityKit.ReflectionCopy(Write));
        JsonIdentityKit.AssertSameMetadata(typeof(AppSettings), Read, JsonIdentityKit.ReflectionCopy(Read));
        JsonIdentityKit.AssertSameMetadata(typeof(AppSettings), Context, JsonIdentityKit.ReflectionCopy(Context));
    }

    [Fact]
    public void TheSettingsCopyEqualsAReflectionCopy()
    {
        var reflection = JsonIdentityKit.ReflectionCopy(Write);
        foreach (var settings in new[] { new AppSettings(), FullSettings() })
        {
            JsonIdentityKit.AssertSameBytes(typeof(AppSettings), settings, Context, JsonSerializerOptions.Default);
            var byReflection = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings, JsonSerializerOptions.Default), JsonSerializerOptions.Default);
            Assert.Equal(JsonSerializer.Serialize(byReflection, reflection), JsonSerializer.Serialize(SettingsMigration.Clone(settings), reflection));
        }
    }

    [Fact]
    public void LooksAndPaletteEntriesReadAsOnReflection()
    {
        var theme = ThemeJsonContext.Default.Options;
        var reflection = JsonIdentityKit.ReflectionCopy(theme);
        var looks = Resources<Look>(".Theme.Looks.", JsonSerializerOptions.Default);
        var palette = Resources<PaletteEntry>(".Theme.Palette.", JsonSerializerOptions.Default);
        Assert.NotEmpty(looks);
        Assert.NotEmpty(palette);
        JsonIdentityKit.AssertSameBytes(typeof(List<Look>), looks, theme, reflection);
        JsonIdentityKit.AssertSameBytes(typeof(List<PaletteEntry>), palette, theme, reflection);
        JsonIdentityKit.AssertSameMetadata(typeof(List<Look>), theme, reflection);
        JsonIdentityKit.AssertSameMetadata(typeof(List<PaletteEntry>), theme, reflection);

        Assert.Equal(looks.Count, LookTable.Looks.Count);
        foreach (var look in looks)
            Assert.Equal(JsonSerializer.Serialize(look, reflection), JsonSerializer.Serialize(LookTable.Get(look.Name), reflection));
        Assert.Equal(palette.Count, Palette.Names.Count());
        foreach (var entry in palette)
        {
            Assert.Equal(Palette.Parse(entry.Value ?? entry.Dark!), Palette.Get(entry.Name, light: false));
            Assert.Equal(Palette.Parse(entry.Value ?? entry.Light!), Palette.Get(entry.Name, light: true));
        }
    }

    private static List<T> Resources<T>(string folder, JsonSerializerOptions options)
    {
        var assembly = typeof(LookTable).Assembly;
        var all = new List<T>();
        foreach (var name in assembly.GetManifestResourceNames()
                     .Where(n => n.Contains(folder, StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            all.AddRange(JsonSerializer.Deserialize<List<T>>(stream, options) ?? new List<T>());
        }
        return all;
    }
}
