using System;
using System.IO;
using System.Threading.Tasks;
using TabForge.Audio.Contracts;
using TabForge.Audio.Contracts.Builtin;
using TabForge.AudioEngine.Builtin.IrLoader;
using TabForge.Services.Settings;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>An impulse-response path from a song opens a network folder only after the user chose a file there.</summary>
public sealed class ImpulseFileRulesTests
{
    [Fact]
    public void LocalFilesOpenAndDeviceOrOtherFilesDoNot()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.True(ImpulseFileRules.IsAllowed(@"C:\IR\cab.wav", [], out _));
        Assert.False(ImpulseFileRules.IsAllowed(@"\\.\C:\IR\cab.wav", [], out _));
        Assert.False(ImpulseFileRules.IsAllowed(@"\\?\UNC\server\share\cab.wav", [@"\\server\share"], out _));
        Assert.False(ImpulseFileRules.IsAllowed(@"C:\Users\me\secret.txt", [], out _));
        Assert.False(ImpulseFileRules.IsAllowed("cab.wav", [], out _));
    }

    [Fact]
    public void NetworkFilesNeedAnAllowedFolder()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.False(ImpulseFileRules.IsAllowed(@"\\server\share\cab.wav", [], out var reason));
        Assert.Equal(ImpulseFileRules.NetworkText, reason);
        Assert.False(ImpulseFileRules.IsAllowed("//server/share/cab.wav", [], out _));
        Assert.True(ImpulseFileRules.IsAllowed(@"\\server\share\IR\cab.wav", [@"\\SERVER\share"], out _));
        Assert.True(ImpulseFileRules.IsAllowed(@"\\server\share\cab.wav", [@"\\server\share\"], out _));
        Assert.False(ImpulseFileRules.IsAllowed(@"\\server\share2\cab.wav", [@"\\server\share"], out _));
        Assert.False(ImpulseFileRules.IsAllowed(@"\\server\share\..\other\cab.wav", [@"\\server\share\IR"], out _));
    }

    [Fact]
    public async Task TheEffectDoesNotOpenARefusedFile()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var effect = new IrLoaderEffect(48000, 512);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string? told = null;
        effect.Problem += (_, text) => told = text;
        effect.SetState(BuiltinState.OneText(IrLoaderEffect.FileKey, @"\\tabforge-no-such-server\share\cab.wav"));
        await effect.Ready.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("network folder", told);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), "a refused path must not be looked up on the network");
    }

    [Fact]
    public async Task AFileThatFailedIsTriedAgainWhenItIsChosenAgain()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "tf-ir-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var file = Path.Combine(folder, "cab.wav");
            using var effect = new IrLoaderEffect(48000, 512);
            effect.SetState(BuiltinState.OneText(IrLoaderEffect.FileKey, file));
            await effect.Ready.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, effect.TailSamples);
            File.WriteAllBytes(file, IrWaveFile.Write([new float[] { 1, 0.5f, 0.25f, 0.1f }], 48000));
            effect.SetState(BuiltinState.OneText(IrLoaderEffect.FileKey, file));
            await effect.Ready.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(effect.TailSamples > 0);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void ChoosingANetworkFileRemembersItsFolderOnce()
    {
        if (!OperatingSystem.IsWindows()) return;
        var settings = new PluginSettings();
        settings.AllowImpulseFile(@"C:\IR\cab.wav");
        Assert.Empty(settings.ImpulseFolders);
        settings.AllowImpulseFile(@"\\server\share\IR\a.wav");
        settings.AllowImpulseFile(@"\\server\share\IR\b.wav");
        Assert.Equal([@"\\server\share\IR"], settings.ImpulseFolders);
    }

    [Fact]
    public void TheFolderListSurvivesTheEngineMessage()
    {
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true)) new SetImpulseFoldersMessage([@"\\server\share", @"\\nas\ir"]).Write(w);
        stream.Position = 0;
        using var r = new BinaryReader(stream);
        Assert.Equal([@"\\server\share", @"\\nas\ir"], SetImpulseFoldersMessage.Read(r).Folders);
    }
}
