using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the broad-type guard: the number of fields PlaybackEngine and AudioEngineClient declare across their partial files only shrinks
//   (BroadTypeFieldBaseline.txt), so state that one part owns goes into a collaborator class instead of onto the shared type.
// Does not own: what the two types do, or the other architecture rules (ArchitectureGuardTests).
// Tests: BroadTypeGuardTests (this file).
public sealed class BroadTypeGuardTests
{
    private static readonly (string Key, string Name)[] BroadTypes =
    {
        ("TabForge.Playback.PlaybackEngine", "PlaybackEngine"),
        ("TabForge.Audio.AudioEngineClient", "AudioEngineClient"),
    };

    // A field, instance or static: a declaration at class level (four spaces in) whose name starts with _ and is followed by ; or by an
    // initializer. A => after the name is a property, and a nested type's members sit deeper, so neither counts.
    private static readonly Regex FieldPattern = new(@"^ {4}\w[^=;{}]*?\s_\w+\s*(?:;|=(?![>=]))", RegexOptions.Compiled | RegexOptions.Multiline);

    [Fact]
    public void BroadTypeFieldsOnlyShrink()
    {
        var repo = ArchitectureScan.RepoRoot();
        var files = ArchitectureScan.SourceFiles(repo);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (key, name) in BroadTypes)
        {
            var part = new Regex(@"\bpartial\s+class\s+" + name + @"\b");
            counts[key] = files.Where(file => Path.GetFileName(file).StartsWith(name, StringComparison.Ordinal))
                .Select(file => ArchitectureScan.Strip(ArchitectureScan.ReadText(file), stripStrings: true))
                .Where(text => part.IsMatch(text))
                .Sum(text => FieldPattern.Matches(text).Count);
            Assert.True(counts[key] > 0, $"BroadTypeFields guard found no field of {key}");
        }
        var baseline = Path.Combine(repo, "Source", "tests", "TabForge.Avalonia.Tests", "BroadTypeFieldBaseline.txt");
        ArchitectureScan.AssertCountRatchet(counts, new Dictionary<string, List<int>>(), baseline, "TABFORGE_ARCH_WRITE_BASELINE", "BroadTypeFields");
    }

    [Theory]
    [InlineData("    private readonly object _gate = new();", true)]
    [InlineData("    private static int _count;", true)]
    [InlineData("    private (int A, int[] B) _pair = (0, Array.Empty<int>());", true)]
    [InlineData("    private ScoreTimeline? _timeline => Volatile.Read(ref _song)?.Timeline;", false)]
    [InlineData("    private const int PanelTimeoutMs = 1000;", false)]
    [InlineData("        public int _nested;", false)]
    [InlineData("        _anchorMs = 0;", false)]
    public void FieldRuleClassifiesDeclarations(string line, bool expectedField)
    {
        Assert.Equal(expectedField, FieldPattern.IsMatch(line));
    }
}
