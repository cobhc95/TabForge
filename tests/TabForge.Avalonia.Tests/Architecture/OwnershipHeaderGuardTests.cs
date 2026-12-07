using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the ownership header guard: every Source/src .cs file carries comment lines "Owns:", "Does not own:" and "Tests:" (// or ///).
//   Files that lacked one when the guard landed sit in OwnershipHeaderBaseline.txt, which may only shrink.
// Does not own: what the headers say (DocTruthTests checks the names they backtick) or the test files' own headers.
// Tests: OwnershipHeaderGuardTests (this file).
public sealed class OwnershipHeaderGuardTests
{
    private static readonly Regex Owns = new(@"^[ \t]*///?[ \t]*Owns:", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex DoesNotOwn = new(@"^[ \t]*///?[ \t]*Does not own:", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex Tests = new(@"^[ \t]*///?[ \t]*Tests?:", RegexOptions.Compiled | RegexOptions.Multiline);

    [Theory]
    [InlineData("// Owns: a.\n// Does not own: b.\n// Tests: C.\nclass X { }", true)]
    [InlineData("/// <summary>\n/// Owns: a.\n/// Does not own: b.\n/// Tests: C.\n/// </summary>\nclass X { }", true)]
    [InlineData("// Owns: a.\n// Does not own: b.\nclass X { }", false)]
    [InlineData("class X { } // Owns: a. Does not own: b. Tests: C.", false)]
    public void HeaderRuleNeedsAllThreeCommentLines(string text, bool expected) => Assert.Equal(expected, HasHeader(text));

    [Fact]
    public void SourceFilesWithoutOwnershipHeaderOnlyShrink()
    {
        var repo = ArchitectureScan.RepoRoot();
        var files = ArchitectureScan.SourceFiles(repo);
        Assert.True(files.Count > 100, $"ownership header guard scanned no source files from {repo}");
        var missing = new HashSet<string>(
            files.Where(f => !HasHeader(File.ReadAllText(f))).Select(f => ArchitectureScan.Relative(repo, f)), System.StringComparer.Ordinal);
        ArchitectureScan.AssertSetRatchet(missing,
            Path.Combine(repo, "Source", "tests", "TabForge.Avalonia.Tests", "OwnershipHeaderBaseline.txt"),
            "TABFORGE_ARCH_WRITE_BASELINE", "OwnershipHeader",
            rel => rel + " has no Owns: / Does not own: / Tests: comment header");
    }

    private static bool HasHeader(string text) => Owns.IsMatch(text) && DoesNotOwn.IsMatch(text) && Tests.IsMatch(text);
}
