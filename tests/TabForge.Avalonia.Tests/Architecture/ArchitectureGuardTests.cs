using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the Phase 1 architecture seams guard: no new static mutable state or static events, no new
//   dependency inside or forming a TabForge namespace cycle, no Core to Avalonia reference, no Core folder naming a layer above its own, no new namespace off its folder
//   path, no engine to Core reference, no engine name in editor code, no new Debug.WriteLine outside the log facade, no new untagged empty
//   catch block and no source line over 300 characters (nor more lines over 200). Each rule is a shrink-only baseline or allows nothing.
// Does not own: product code, the theme/drawing/layout token rules (their own test files) or docs truth.
// Tests: ArchitectureGuardTests (this file).
public sealed class ArchitectureGuardTests
{
    private const string WriteBaselineEnvVar = "TABFORGE_ARCH_WRITE_BASELINE";

    private static readonly Regex StaticTokenPattern = new(@"\bstatic\b", RegexOptions.Compiled);
    private static readonly Regex StaticEventPattern = new(@"\bstatic\s+event\b", RegexOptions.Compiled);
    private static readonly Regex StaticClassPattern = new(@"\bstatic\s+(?:partial\s+)?class\b", RegexOptions.Compiled);
    private static readonly Regex UsingStaticPattern = new(@"^\s*(?:global\s+)?using\s+static\b", RegexOptions.Compiled);
    private static readonly Regex ThreadStaticPattern = new(@"ThreadStatic", RegexOptions.Compiled);
    private static readonly char[] FieldTerminators = { '=', ';', '{' };
    private static readonly Regex MemberModifierPattern = new(@"\b(?:public|private|protected|internal|static|readonly|volatile|unsafe|new|required)\b\s*", RegexOptions.Compiled);
    private static readonly Regex DelegateTypePattern = new(@"^(?:Func|Action|Predicate|Comparison|Converter)\b", RegexOptions.Compiled);
    // Mutable by construction: growable collections, builders and arrays (elements stay writable after init).
    private static readonly Regex MutableTypePattern = new(
        @"\b(?:List|Dictionary|HashSet|Queue|Stack|LinkedList|SortedDictionary|SortedList|SortedSet|ConcurrentDictionary|ConcurrentBag|ConcurrentQueue|ConcurrentStack|ConditionalWeakTable|BlockingCollection|ObservableCollection|StringBuilder)\b|\[\s*,*\s*\]",
        RegexOptions.Compiled);

    private static readonly Regex NamespacePattern = new(@"^\s*namespace\s+([A-Za-z_][\w\.]*)", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex TabForgeUsingPattern = new(@"^\s*(?:global\s+)?using\s+(?:[A-Za-z_]\w*\s*=\s*)?TabForge\.([A-Za-z_][\w\.]*)", RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex AvaloniaUsingPattern = new(@"^\s*(?:global\s+)?using\s+(?:static\s+)?(?:[A-Za-z_]\w*\s*=\s*)?(Avalonia(?=\s*;|\.)|TabForge\.Avalonia(?=\s*;|\.))", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex AvaloniaReferencePattern = new(@"<(ProjectReference|PackageReference)\s[^>]*Include=""[^""]*Avalonia", RegexOptions.Compiled);   // a real reference, not InternalsVisibleTo
    private static readonly Regex ProjectReferencePattern = new(@"<ProjectReference\s[^>]*Include=""([^""]+)""", RegexOptions.Compiled);
    // TabForge.AudioEngine as a using, an alias or a qualified name, also written from inside the TabForge namespace as AudioEngine.X.
    private static readonly Regex EngineNamePattern = new(@"(?<![\w.])(?:global::)?(?:TabForge\s*\.\s*)?AudioEngine\s*\.", RegexOptions.Compiled);
    private const string AppSource = "Source/src/TabForge.Avalonia/";
    // The exe hosts the engine's process modes (Program), and the diagnostics and self-tests drive engine classes on purpose.
    private static readonly string[] EngineNameAllowedIn = { AppSource + "App/Program.cs", AppSource + "Diagnostics/", AppSource + "SelfTests/" };
    private static readonly string[] EngineNameAllowedFiles =
    {
        // The bundled Wine's first-run setup runs in the editor process before bridged plug-ins are identified; this file is its only door.
        AppSource + "Views/Fx/WineSetup.cs",
    };
    // Core's layers, lowest first: Models, Platform (the ports and Theme), the domain folders, then Presenters and Score. A folder names no layer above its own.
    private const string CoreSource = "Source/src/TabForge.Core/";
    private const string ContractsSource = "Source/src/TabForge.Audio.Contracts/";
    private static readonly string[] DomainLayer = { "Audio", "Documents", "Features", "Playback", "Plugins", "Services" };   // folders, and the namespaces under TabForge they hold
    private static readonly string[] PresentationLayer = { "Presenters", "Score" };
    private static readonly Regex TabForgeNamespacePattern = new(@"^\s*namespace\s+TabForge\.([A-Za-z_][\w\.]*)", RegexOptions.Compiled | RegexOptions.Multiline);
    // A using, an alias, a namespace line or a qualified name: everything written after "TabForge.".
    private static readonly Regex TabForgeNamePattern = new(@"(?<![\w.])(?:global::\s*)?TabForge\s*\.\s*([A-Za-z_]\w*(?:\s*\.\s*[A-Za-z_]\w*)*)", RegexOptions.Compiled);
    private static readonly Regex WhitespacePattern = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex XmlCommentPattern = new(@"<!--.*?-->", RegexOptions.Compiled | RegexOptions.Singleline);

    // A file's namespace is its project's root namespace plus its folder path: the whole path, or its first two folder levels (deeper folders may share the second level's namespace).
    private const string AllSource = "Source/src/";
    private static readonly Dictionary<string, string> RootNamespaces = new(StringComparer.Ordinal)
    {
        ["TabForge.Core"] = "TabForge", ["TabForge.Avalonia"] = "TabForge.Avalonia",
        ["TabForge.AudioEngine"] = "TabForge.AudioEngine", ["TabForge.Audio.Contracts"] = "TabForge.Audio.Contracts",
    };
    // The exceptions: a folder (ends in /) or a file, and the project or folder whose namespace it takes instead. Each is forced, by what its comment says.
    private static readonly (string Path, string Home)[] NamespaceHomes =
    {
        // One static partial class SelfTest spans every self-test folder, and a partial type has one namespace: the bare TabForge.
        ("TabForge.Avalonia/SelfTests/", "TabForge.Core"),
        // The class TabForge.Avalonia.MainWindow: a namespace cannot share the name of a type, so its folder keeps the project's namespace.
        ("TabForge.Avalonia/MainWindow/", "TabForge.Avalonia"),
        // The per-OS halves of the platform ports: the Windows folder is left out of the portable build, so users import the one namespace every target has.
        ("TabForge.Audio.Contracts/Platform/", "TabForge.Audio.Contracts/Platform"),
        // Partial parts of SettingsCatalog that sit with their feature: a partial type has one namespace, the one of its home folder.
        ("TabForge.Core/Audio/Metering/MasterMeterSettingsRows.cs", "TabForge.Core/Services/Settings"),
        ("TabForge.Core/Features/Band/BandSettingsRows.cs", "TabForge.Core/Services/Settings"),
        ("TabForge.Core/Features/KeyboardMode/KeyboardModeSettingsRows.cs", "TabForge.Core/Services/Settings"),
        ("TabForge.Core/Features/LiveInput/LiveInputSettingsRows.cs", "TabForge.Core/Services/Settings"),
        ("TabForge.Core/Features/Video/VideoSettingsRows.cs", "TabForge.Core/Services/Settings"),
        // Partial parts of AudioEngineClient, PlaybackEngine and ScoreToMidiCompiler that sit in a sub-folder of their type's folder: the same rule.
        ("TabForge.Core/Audio/ActiveOn/AudioEngineClient.ActiveOn.cs", "TabForge.Core/Audio"),
        ("TabForge.Core/Playback/Articulations/PlaybackEngine.Articulations.cs", "TabForge.Core/Playback"),
        ("TabForge.Core/Playback/Articulations/ScoreToMidiCompiler.Articulations.cs", "TabForge.Core/Playback"),
        // The engine's two partial types: EngineHost has parts in Host and Mixing, EngineSession in Session and Mixing, and EnginePitch.cs holds a part
        // of both. A partial type has one namespace, so no folder's own name fits all three: they keep the project's.
        ("TabForge.AudioEngine/Host/EngineHarness.cs", "TabForge.AudioEngine"),
        ("TabForge.AudioEngine/Host/EngineHost.Commands.cs", "TabForge.AudioEngine"),
        ("TabForge.AudioEngine/Host/EngineHost.Windows.cs", "TabForge.AudioEngine"),
        ("TabForge.AudioEngine/Host/EngineHost.cs", "TabForge.AudioEngine"),
        ("TabForge.AudioEngine/Host/EngineHostCommands.cs", "TabForge.AudioEngine"),
        ("TabForge.AudioEngine/Session/", "TabForge.AudioEngine"),
        ("TabForge.AudioEngine/Mixing/EnginePitch.cs", "TabForge.AudioEngine"),
        ("TabForge.AudioEngine/Mixing/EngineRender.cs", "TabForge.AudioEngine"),
    };

    private static readonly Regex DebugWriteLinePattern = new(@"Debug\.WriteLine", RegexOptions.Compiled);

    private static readonly Regex EmptyCatchPattern = new(@"catch\s*(\([^)]*\))?\s*\{\s*\}", RegexOptions.Compiled | RegexOptions.Singleline);

    private static string BaselinePath(string repo, string file) =>
        Path.Combine(repo, "Source", "tests", "TabForge.Avalonia.Tests", file);

    private static IReadOnlyList<string> ScannedSources(string repo, string rule)
    {
        var files = ArchitectureScan.SourceFiles(repo);
        Assert.True(files.Count > 100, $"{rule} guard scanned no source files from {repo}");
        return files;
    }

    [Fact]
    public void StaticStateOnlyShrinks()
    {
        var repo = ArchitectureScan.RepoRoot();
        var files = ScannedSources(repo, "StaticState");
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var lines = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            string text;
            try
            {
                text = ArchitectureScan.ReadText(file);
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
            var stripped = ArchitectureScan.Strip(text, stripStrings: true);
            var split = stripped.Split('\n');
            string? previousSignificant = null;
            var hits = new List<int>();
            for (int i = 0; i < split.Length; i++)
            {
                if (IsStaticStateLine(split[i], previousSignificant))
                    hits.Add(i + 1);
                if (split[i].Trim().Length > 0)
                    previousSignificant = split[i];
            }
            if (hits.Count > 0)
            {
                var rel = ArchitectureScan.Relative(repo, file);
                counts[rel] = hits.Count;
                lines[rel] = hits;
            }
        }
        ArchitectureScan.AssertCountRatchet(counts, lines, BaselinePath(repo, "StaticStateBaseline.txt"), WriteBaselineEnvVar, "StaticState");
    }

    internal static bool IsStaticStateLine(string line, string? previousSignificantLine)
    {
        if (!StaticTokenPattern.IsMatch(line))
            return false;
        if (StaticEventPattern.IsMatch(line))
            return true;
        if (UsingStaticPattern.IsMatch(line))
            return false;
        if (StaticClassPattern.IsMatch(line))
            return false;
        if (line.Contains("=>", StringComparison.Ordinal))
            return false;
        if (line.Contains("const ", StringComparison.Ordinal))
            return false;
        bool isReadonly = Regex.IsMatch(line, @"\breadonly\b");
        if (previousSignificantLine is not null && ThreadStaticPattern.IsMatch(previousSignificantLine))
            return false;
        // A method has its parameter list before any field terminator or body; a field initializer
        // keeps the = before any call parens, so only the method shape is skipped here.
        // A tuple type's paren follows a space, comma or angle bracket; a method's follows its name.
        int end = line.IndexOfAny(FieldTerminators);
        for (int paren = line.IndexOf('('); paren > 0 && (end < 0 || paren < end); paren = line.IndexOf('(', paren + 1))
        {
            if (char.IsLetterOrDigit(line[paren - 1]) || line[paren - 1] is '_' or '>')
                return false;
        }
        if (line.Contains('{'))
        {
            // A setter of any access is state; a get-only property is state only when its type is mutable.
            return line.Contains("set;", StringComparison.Ordinal) || HasMutableMemberType(line);
        }
        // A readonly field is state only when its type is mutable (collection, builder, array).
        return !isReadonly || HasMutableMemberType(line);
    }

    // The declared type is the text before the member name: modifiers and the initializer are dropped.
    private static bool HasMutableMemberType(string line)
    {
        int end = line.IndexOfAny(FieldTerminators);
        var head = MemberModifierPattern.Replace(end < 0 ? line : line.Substring(0, end), string.Empty).Trim();
        int space = head.LastIndexOf(' ');
        if (space <= 0)
            return false;
        var type = head.Substring(0, space).Trim();
        return !DelegateTypePattern.IsMatch(type) && MutableTypePattern.IsMatch(type);
    }

    [Theory]
    [InlineData("    private static int _count;", true)]
    [InlineData("    public static event Action? Changed;", true)]
    [InlineData("    private static Lazy<int> _cache = new(Make);", true)]
    [InlineData("    public static Foo Current { get; private set; }", true)]
    [InlineData("    public static Foo Current { get; set; } = new();", true)]
    [InlineData("    private static readonly List<string> Names = new();", true)]
    [InlineData("    private static readonly Dictionary<string, int> Map = new();", true)]
    [InlineData("    private static readonly string[] Keys = { \"a\" };", true)]
    [InlineData("    public static List<string> Notes { get; } = new();", true)]
    [InlineData("    private static readonly StringBuilder Sb = new();", true)]
    [InlineData("    private const int Max = 3;", false)]
    [InlineData("    private static readonly int Max = 3;", false)]
    [InlineData("    private static readonly string Name = \"a\";", false)]
    [InlineData("    private static readonly object Gate = new();", false)]
    [InlineData("    private static readonly Lazy<int> Cache = new(Make);", false)]
    [InlineData("    private static readonly IReadOnlyList<string> Names = new[] { \"a\" };", false)]
    [InlineData("    private static readonly ImmutableArray<int> Ids = ImmutableArray.Create(1);", false)]
    [InlineData("    private static readonly Func<List<int>> Make = () => new();", false)]
    [InlineData("    public static Foo Default { get; } = new();", false)]
    [InlineData("    public static int Compute(int x) { return x; }", false)]
    [InlineData("    private static readonly (string Name, int Id)[] Rows =", true)]
    [InlineData("    private static readonly Dictionary<string, (int, int)> Pairs = new();", true)]
    [InlineData("    private static readonly IReadOnlyList<(string Name, int Id)> Rows = Make();", false)]
    [InlineData("    private static (int, int) Pair(int x) { return (x, x); }", false)]
    [InlineData("    public static Task<List<int>> Load(int x) => null;", false)]
    [InlineData("    private static readonly Func<List<int>> Make;", false)]
    public void StaticStateRuleClassifiesPatterns(string line, bool expectedHit)
    {
        Assert.Equal(expectedHit, IsStaticStateLine(line, null));
    }

    // The unit is one dependency inside a cycle group (namespaces that all reach each other), not the group: a using between two namespaces
    // already in one group is a new edge and fails. A new cycle anywhere is made of new edges, so "no new cycle" is kept by the same check.
    [Fact]
    public void NamespaceCycleEdgesOnlyShrink()
    {
        var repo = ArchitectureScan.RepoRoot();
        var files = ScannedSources(repo, "NamespaceCycleEdges");
        var graph = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var firstFile = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            string text;
            try
            {
                text = ArchitectureScan.ReadText(file);
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
            // Limitation: only using directives are edges; fully qualified TabForge names are not seen.
            var stripped = ArchitectureScan.Strip(text, stripStrings: true);
            var ns = NamespacePattern.Match(stripped);
            if (!ns.Success)
                continue;
            var from = ns.Groups[1].Value;
            if (!graph.TryGetValue(from, out var edges))
            {
                edges = new HashSet<string>(StringComparer.Ordinal);
                graph[from] = edges;
            }
            foreach (Match u in TabForgeUsingPattern.Matches(stripped))
            {
                var to = "TabForge." + u.Groups[1].Value;
                if (to.Equals(from, StringComparison.Ordinal))
                    continue;
                edges.Add(to);
                firstFile.TryAdd(Edge(from, to), ArchitectureScan.Relative(repo, file));
            }
        }
        ArchitectureScan.AssertSetRatchet(CycleEdges(graph), BaselinePath(repo, "CycleEdgeBaseline.txt"), WriteBaselineEnvVar, "NamespaceCycleEdges",
            edge => $"{edge} (e.g. {firstFile[edge]})");
    }

    private static string Edge(string from, string to) => from + " -> " + to;

    // Every dependency whose two ends are in the same cycle group.
    internal static HashSet<string> CycleEdges(Dictionary<string, HashSet<string>> graph)
    {
        foreach (var to in graph.Values.SelectMany(e => e).Where(n => !graph.ContainsKey(n)).ToList())
            graph[to] = new HashSet<string>(StringComparer.Ordinal);
        var groupOf = new Dictionary<string, int>(StringComparer.Ordinal);
        var groups = FindNamespaceCycles(graph);
        for (int i = 0; i < groups.Count; i++)
        {
            foreach (var node in groups[i])
                groupOf[node] = i;
        }
        return graph
            .SelectMany(kv => kv.Value.Where(to => groupOf.TryGetValue(kv.Key, out int a) && groupOf.TryGetValue(to, out int b) && a == b).Select(to => Edge(kv.Key, to)))
            .ToHashSet(StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("C", "B", null, "C -> B")]   // a new dependency inside the group fails
    [InlineData("A", "D", null, null)]   // one to a namespace outside it is not this rule's business
    [InlineData(null, null, "B -> A", "B -> A")]   // a baseline line that no longer occurs fails as stale
    public void CycleEdgeRuleSeesEachDependencyInsideAGroup(string? from, string? to, string? staleLine, string? expectedInFailure)
    {
        var graph = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal) { ["A"] = new() { "B" }, ["B"] = new() { "C" }, ["C"] = new() { "A" } };
        var baseline = new HashSet<string>(StringComparer.Ordinal) { "A -> B", "B -> C", "C -> A" };
        if (from is not null && to is not null)
            graph[from].Add(to);
        if (staleLine is not null)
            baseline.Add(staleLine);
        var failure = Record.Exception(() => ArchitectureScan.CheckSet("Synthetic", "UNUSED", CycleEdges(graph), baseline));
        if (expectedInFailure is null)
            Assert.Null(failure);
        else
            Assert.Contains(expectedInFailure, Assert.IsAssignableFrom<Exception>(failure).Message, StringComparison.Ordinal);
    }

    private static List<List<string>> FindNamespaceCycles(Dictionary<string, HashSet<string>> graph)
    {
        var cycles = new List<List<string>>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var low = new Dictionary<string, int>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        var onStack = new HashSet<string>(StringComparer.Ordinal);
        int counter = 0;
        foreach (var node in graph.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (!index.ContainsKey(node))
                Visit(node);
        }
        return cycles;

        void Visit(string v)
        {
            index[v] = counter;
            low[v] = counter;
            counter++;
            stack.Push(v);
            onStack.Add(v);
            foreach (var w in graph[v].OrderBy(x => x, StringComparer.Ordinal))
            {
                if (!index.ContainsKey(w))
                {
                    Visit(w);
                    low[v] = Math.Min(low[v], low[w]);
                }
                else if (onStack.Contains(w))
                {
                    low[v] = Math.Min(low[v], index[w]);
                }
            }
            if (low[v] == index[v])
            {
                var component = new List<string>();
                string w;
                do
                {
                    w = stack.Pop();
                    onStack.Remove(w);
                    component.Add(w);
                } while (!w.Equals(v, StringComparison.Ordinal));
                if (component.Count > 1)
                    cycles.Add(component);
            }
        }
    }

    [Fact]
    public void CoreNeverReferencesAvalonia()
    {
        var repo = ArchitectureScan.RepoRoot();
        var files = ScannedSources(repo, "CoreNoAvalonia");
        var hits = new List<string>();
        foreach (var file in files)
        {
            var rel = ArchitectureScan.Relative(repo, file);
            if (!rel.StartsWith("Source/src/TabForge.Core/", StringComparison.Ordinal))
                continue;
            string text;
            try
            {
                text = ArchitectureScan.ReadText(file);
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
            var stripped = ArchitectureScan.Strip(text, stripStrings: true);
            foreach (Match m in AvaloniaUsingPattern.Matches(stripped))
                hits.Add($"{rel}:{ArchitectureScan.LineOf(stripped, m.Index)}");
        }
        var csproj = Path.Combine(repo, "Source", "src", "TabForge.Core", "TabForge.Core.csproj");
        try
        {
            var csprojText = XmlCommentPattern.Replace(File.ReadAllText(csproj), " ");
            foreach (Match m in AvaloniaReferencePattern.Matches(csprojText))
                hits.Add($"Source/src/TabForge.Core/TabForge.Core.csproj:{ArchitectureScan.LineOf(csprojText, m.Index)}");
        }
        catch (IOException)
        {
            hits.Add("Source/src/TabForge.Core/TabForge.Core.csproj: unreadable");
        }
        catch (UnauthorizedAccessException)
        {
            hits.Add("Source/src/TabForge.Core/TabForge.Core.csproj: unreadable");
        }
        hits.Sort(StringComparer.Ordinal);
        Assert.True(hits.Count == 0, "Core references Avalonia, which is never allowed:\n" + string.Join("\n", hits.Take(20)) + (hits.Count > 20 ? $"\n... and {hits.Count - 20} more" : string.Empty));
    }

    // Inside Core a folder names only its own layer and the ones below; Audio.Contracts names only the namespaces its own files declare.
    [Fact]
    public void CoreLayersOnlyNameLowerLayers()
    {
        var repo = ArchitectureScan.RepoRoot();
        var texts = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in ScannedSources(repo, "CoreLayers"))
        {
            var rel = ArchitectureScan.Relative(repo, file);
            if (!rel.StartsWith(CoreSource, StringComparison.Ordinal) && !rel.StartsWith(ContractsSource, StringComparison.Ordinal))
                continue;
            try
            {
                texts[rel] = ArchitectureScan.Strip(ArchitectureScan.ReadText(file), stripStrings: true);
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
        }
        Assert.True(texts.Count > 100, $"CoreLayers guard scanned no Core source files from {repo}");
        var contractsOwn = DeclaredNamespaces(texts, ContractsSource).ToHashSet(StringComparer.Ordinal);
        // Inside the TabForge namespace a name also starts at a Core namespace root: Services.Log.Trace is TabForge.Services.Log.Trace.
        var roots = DeclaredNamespaces(texts, CoreSource).Select(ns => ns.Split('.')[0]).Distinct(StringComparer.Ordinal);
        var shortNamePattern = new Regex(@"(?<![\w.])((?:" + string.Join("|", roots) + @")(?:\s*\.\s*[A-Za-z_]\w*)+)");
        var hits = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (rel, text) in texts)
        {
            bool contracts = rel.StartsWith(ContractsSource, StringComparison.Ordinal);
            var folder = contracts ? string.Empty : rel.Substring(CoreSource.Length).Split('/')[0];
            var names = TabForgeNamePattern.Matches(text).Select(m => m.Groups[1].Value);
            if (!contracts)
                names = names.Concat(shortNamePattern.Matches(text).Select(m => m.Groups[1].Value));
            foreach (var name in names.Select(n => WhitespacePattern.Replace(n, string.Empty)))
            {
                var root = name.Split('.')[0];
                bool allowed = contracts
                    ? contractsOwn.Any(ns => IsUnder(name, ns))
                    : IsUnder(name, "Audio.Contracts") || !IsLayerAbove(folder, root);
                if (!allowed)
                    hits.Add($"{rel}|TabForge.{root}");
            }
        }
        ArchitectureScan.AssertSetRatchet(hits, BaselinePath(repo, "LayerBaseline.txt"), WriteBaselineEnvVar, "CoreLayers");
    }

    private static IEnumerable<string> DeclaredNamespaces(SortedDictionary<string, string> texts, string under) =>
        texts.Where(t => t.Key.StartsWith(under, StringComparison.Ordinal)).SelectMany(t => TabForgeNamespacePattern.Matches(t.Value).Select(m => m.Groups[1].Value));

    private static bool IsUnder(string name, string ns) =>
        name.Equals(ns, StringComparison.Ordinal) || name.StartsWith(ns + ".", StringComparison.Ordinal);

    // Folders outside the four layers (Docking, Menus, Presets and the like) are not placed yet and are not checked.
    private static bool IsLayerAbove(string folder, string namespaceRoot) => folder switch
    {
        "Models" => namespaceRoot != "Models",
        "Platform" => DomainLayer.Contains(namespaceRoot) || PresentationLayer.Contains(namespaceRoot),
        _ => DomainLayer.Contains(folder) && PresentationLayer.Contains(namespaceRoot),
    };

    [Theory]
    [InlineData("Models", "Platform", true)]
    [InlineData("Models", "Plugins", true)]
    [InlineData("Models", "Models", false)]
    [InlineData("Platform", "Models", false)]
    [InlineData("Platform", "Services", true)]
    [InlineData("Platform", "Score", true)]
    [InlineData("Services", "Platform", false)]
    [InlineData("Services", "Plugins", false)]
    [InlineData("Features", "Presenters", true)]
    [InlineData("Documents", "Score", true)]
    [InlineData("Presenters", "Score", false)]
    [InlineData("Score", "Presenters", false)]
    public void CoreLayerRuleClassifiesFolders(string folder, string namespaceRoot, bool expectedAbove)
    {
        Assert.Equal(expectedAbove, IsLayerAbove(folder, namespaceRoot));
    }

    // The files that still differ are counted per folder and declared namespace in NamespaceBaseline.txt; a count only shrinks.
    [Fact]
    public void NamespaceFollowsFolder()
    {
        var repo = ArchitectureScan.RepoRoot();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var file in ScannedSources(repo, "NamespaceFolder"))
        {
            var rel = ArchitectureScan.Relative(repo, file);
            string text;
            try
            {
                text = ArchitectureScan.ReadText(file);
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
            var ns = NamespacePattern.Match(ArchitectureScan.Strip(text, stripStrings: true));
            var declared = ns.Success ? ns.Groups[1].Value : "(global)";
            if (declared.Equals(ExpectedNamespace(rel, 2), StringComparison.Ordinal) || declared.Equals(ExpectedNamespace(rel, int.MaxValue), StringComparison.Ordinal))
                continue;
            var key = rel.Substring(AllSource.Length, rel.LastIndexOf('/') - AllSource.Length) + "|" + declared;
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }
        Assert.All(NamespaceHomes, e => Assert.True(e.Path.EndsWith('/') ? Directory.Exists(Path.Combine(repo, AllSource + e.Path)) : File.Exists(Path.Combine(repo, AllSource + e.Path)),
            $"{e.Path} is a namespace exception but does not exist: remove its entry"));
        ArchitectureScan.AssertCountRatchet(counts, new Dictionary<string, List<int>>(), BaselinePath(repo, "NamespaceBaseline.txt"), WriteBaselineEnvVar, "NamespaceFolder");
    }

    private static string ExpectedNamespace(string rel, int folderLevels)
    {
        var path = rel.Substring(AllSource.Length);
        var home = NamespaceHomes.FirstOrDefault(e => e.Path.EndsWith('/') ? path.StartsWith(e.Path, StringComparison.Ordinal) : path.Equals(e.Path, StringComparison.Ordinal)).Home;
        var parts = (home ?? path.Substring(0, path.LastIndexOf('/'))).Split('/');
        return string.Join(".", parts.Skip(1).Take(folderLevels).Prepend(RootNamespaces[parts[0]]));
    }

    [Theory]
    [InlineData("TabForge.Core/Score/Editing/X.cs", "TabForge.Score.Editing", "TabForge.Score.Editing")]
    [InlineData("TabForge.Core/Services/Export/LegacyGp/X.cs", "TabForge.Services.Export", "TabForge.Services.Export.LegacyGp")]
    [InlineData("TabForge.Core/Features/Recording/Rules/X.cs", "TabForge.Features.Recording", "TabForge.Features.Recording.Rules")]
    [InlineData("TabForge.Audio.Contracts/X.cs", "TabForge.Audio.Contracts", "TabForge.Audio.Contracts")]
    [InlineData("TabForge.Audio.Contracts/Midi/Processors/X.cs", "TabForge.Audio.Contracts.Midi.Processors", "TabForge.Audio.Contracts.Midi.Processors")]
    [InlineData("TabForge.Audio.Contracts/Platform/Windows/X.cs", "TabForge.Audio.Contracts.Platform", "TabForge.Audio.Contracts.Platform")]
    [InlineData("TabForge.Avalonia/SelfTests/Release/Fuzz/X.cs", "TabForge", "TabForge")]
    [InlineData("TabForge.Avalonia/MainWindow/Menus/X.cs", "TabForge.Avalonia", "TabForge.Avalonia")]
    [InlineData("TabForge.Core/Features/Video/VideoSettingsRows.cs", "TabForge.Services.Settings", "TabForge.Services.Settings")]
    [InlineData("TabForge.AudioEngine/Session/X.cs", "TabForge.AudioEngine", "TabForge.AudioEngine")]
    public void NamespaceRuleMapsFoldersToNamespaces(string path, string twoLevels, string wholePath)
    {
        Assert.Equal(twoLevels, ExpectedNamespace(AllSource + path, 2));
        Assert.Equal(wholePath, ExpectedNamespace(AllSource + path, int.MaxValue));
    }

    // The engine sees the app only through Audio.Contracts, and Contracts stands alone: checked in the project files and in the built assemblies.
    [Theory]
    [InlineData("TabForge.AudioEngine", typeof(TabForge.AudioEngine.Isolation.PluginInfoProbe), "TabForge.Core")]
    [InlineData("TabForge.Audio.Contracts", typeof(TabForge.Audio.Contracts.EngineCommand), "TabForge")]
    public void EngineNeverReferencesCoreAndContractsReferencesNoTabForgeProject(string project, Type inAssembly, string banned)
    {
        var csproj = XmlCommentPattern.Replace(File.ReadAllText(Path.Combine(ArchitectureScan.RepoRoot(), "Source", "src", project, project + ".csproj")), " ");
        var hits = ProjectReferencePattern.Matches(csproj).Select(m => Path.GetFileNameWithoutExtension(m.Groups[1].Value.Replace('\\', '/')))
            .Concat(inAssembly.Assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty))
            .Where(name => name.Equals(banned, StringComparison.OrdinalIgnoreCase) || name.StartsWith(banned + ".", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Assert.True(hits.Count == 0, $"{project} must not reference {banned}*: " + string.Join(", ", hits));
    }

    // The editor shares code with the engine only through Audio.Contracts; the engine runs in its own process.
    [Fact]
    public void EditorNamesTheEngineOnlyAtItsEntryPoints()
    {
        var repo = ArchitectureScan.RepoRoot();
        var hits = new List<string>();
        var scanned = 0;
        foreach (var file in ScannedSources(repo, "EditorNoEngine"))
        {
            var rel = ArchitectureScan.Relative(repo, file);
            if (!rel.StartsWith(AppSource, StringComparison.Ordinal))
                continue;
            scanned++;
            if (EngineNameAllowedIn.Any(allowed => rel.StartsWith(allowed, StringComparison.Ordinal)) || EngineNameAllowedFiles.Contains(rel, StringComparer.Ordinal))
                continue;
            string text;
            try
            {
                text = ArchitectureScan.ReadText(file);
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
            var stripped = ArchitectureScan.Strip(text, stripStrings: true);
            foreach (Match m in EngineNamePattern.Matches(stripped))
                hits.Add($"{rel}:{ArchitectureScan.LineOf(stripped, m.Index)}");
        }
        Assert.True(scanned > 100, $"EditorNoEngine guard scanned no app source files from {repo}");
        Assert.All(EngineNameAllowedFiles, allowed => Assert.True(File.Exists(Path.Combine(repo, allowed)), $"{allowed} is on the allow-list but does not exist: remove its entry"));
        hits.Sort(StringComparer.Ordinal);
        Assert.True(hits.Count == 0, "Editor code names TabForge.AudioEngine outside Program, Diagnostics and SelfTests (share pure code through Audio.Contracts instead):\n" + string.Join("\n", hits.Take(20)) + (hits.Count > 20 ? $"\n... and {hits.Count - 20} more" : string.Empty));
    }

    private const string DragAdapter = AppSource + "Platform/DragDrop/DroppedFileUris.cs";
    // An obsolete API is silenced only in these files, each for the one API named: a pragma elsewhere would also hide the next obsolete API used there.
    private static readonly string[] ObsoleteSilencedIn =
    {
        DragAdapter,   // Avalonia's IDataObject drag API: every read of drag data goes through this file, so the move to the new drag API is here only
        AppSource + "Platform/AvaloniaUiThread.cs",   // DispatcherPriority.DataBind
        CoreSource + "Services/Export/GuitarProExporter.cs",   // alphaTab's master-bar double bar
        CoreSource + "Services/Export/LegacyGp/LegacyGpWriter.MasterBars.cs",   // alphaTab's master-bar double bar
    };
    private static readonly Regex ObsoleteSilencedPattern = new(@"#pragma\s+warning\s+disable\b[^\n]*\bCS0618\b", RegexOptions.Compiled);
    private static readonly Regex DragDataPattern = new(@"\bI?DataObject\b", RegexOptions.Compiled);

    [Fact]
    public void ObsoleteApisAreSilencedOnlyInTheListedFilesAndDragDataIsReadInOne()
    {
        var repo = ArchitectureScan.RepoRoot();
        var files = ScannedSources(repo, "ObsoleteSilenced");
        ArchitectureScan.ScanCounts(repo, files, ObsoleteSilencedPattern, stripStrings: true, static _ => true, out var silenced, out _);
        ArchitectureScan.ScanCounts(repo, files, DragDataPattern, stripStrings: true, static _ => true, out var drags, out _);
        Assert.All(ObsoleteSilencedIn, allowed => Assert.True(silenced.ContainsKey(allowed), $"{allowed} is on the allow-list but silences nothing: remove its entry"));
        var extra = silenced.Keys.Except(ObsoleteSilencedIn).Order(StringComparer.Ordinal).ToList();
        Assert.True(extra.Count == 0, "CS0618 is silenced outside the allow-list (use the current API, or go through the listed file):\n" + string.Join("\n", extra));
        var named = drags.Keys.Where(rel => rel != DragAdapter).Order(StringComparer.Ordinal).ToList();
        Assert.True(named.Count == 0, "Drag data is read only through DroppedFileUris; these files name IDataObject / DataObject:\n" + string.Join("\n", named));
    }

    [Fact]
    public void DebugWriteLineOnlyShrinks()
    {
        var repo = ArchitectureScan.RepoRoot();
        var files = ScannedSources(repo, "DebugWriteLine");
        ArchitectureScan.ScanCounts(repo, files, DebugWriteLinePattern, stripStrings: true, static f => !IsLogFacade(f), out var counts, out var lines);
        ArchitectureScan.AssertCountRatchet(counts, lines, BaselinePath(repo, "DebugWriteLineBaseline.txt"), WriteBaselineEnvVar, "DebugWriteLine");
    }

    private static bool IsLogFacade(string path)
    {
        var name = Path.GetFileName(path);
        return name is not null
            && (name.Equals("Trace.cs", StringComparison.OrdinalIgnoreCase) || name.Equals("ErrorLog.cs", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void EmptyCatchOnlyShrinks()
    {
        var repo = ArchitectureScan.RepoRoot();
        var files = ScannedSources(repo, "EmptyCatch");
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var lines = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            string text;
            try
            {
                text = ArchitectureScan.ReadText(file);
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
            var stripped = ArchitectureScan.Strip(text, stripStrings: true);
            var matches = EmptyCatchPattern.Matches(stripped);
            if (matches.Count == 0)
                continue;
            var originalLines = text.Split('\n');
            var untagged = new List<int>();
            foreach (Match m in matches)
            {
                int start = ArchitectureScan.LineOf(stripped, m.Index);
                int end = ArchitectureScan.LineOf(stripped, m.Index + m.Length);
                bool tagged = false;
                for (int line = Math.Max(1, start - 1); line <= end && line <= originalLines.Length; line++)
                {
                    if (originalLines[line - 1].Contains("swallow:", StringComparison.Ordinal))
                    {
                        tagged = true;
                        break;
                    }
                }
                if (!tagged)
                    untagged.Add(start);
            }
            if (untagged.Count > 0)
            {
                var rel = ArchitectureScan.Relative(repo, file);
                counts[rel] = untagged.Count;
                lines[rel] = untagged;
            }
        }
        ArchitectureScan.AssertCountRatchet(counts, lines, BaselinePath(repo, "BareCatchBaseline.txt"), WriteBaselineEnvVar, "EmptyCatch");
    }

    private const string LongLineTotalKey = "total-over-200";
    private const int LongLineSlack = 25;   // the total is re-recorded only after it fell by more than this

    // No source line is over 300 characters, but for the per-file counts in LongLineBaseline.txt. Its total-over-200 entry is the number of
    // lines over 200 characters: it never grows, so a file budget is not met by packing statements onto long lines.
    [Fact]
    public void LongLinesOnlyShrink()
    {
        var repo = ArchitectureScan.RepoRoot();
        var baseline = BaselinePath(repo, "LongLineBaseline.txt");
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var lines = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        int over200 = 0;
        foreach (var file in ScannedSources(repo, "LongLines"))
        {
            string[] split;
            try
            {
                split = ArchitectureScan.ReadText(file).Split('\n');
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
            var hits = Enumerable.Range(1, split.Length).Where(n => split[n - 1].TrimEnd('\r').Length > 300).ToList();
            over200 += split.Count(line => line.TrimEnd('\r').Length > 200);
            if (hits.Count == 0)
                continue;
            var rel = ArchitectureScan.Relative(repo, file);
            counts[rel] = hits.Count;
            lines[rel] = hits;
        }
        bool seed = Environment.GetEnvironmentVariable(WriteBaselineEnvVar) == "1";
        int recorded = !seed && File.Exists(baseline) ? ArchitectureScan.LoadCountBaseline(baseline).GetValueOrDefault(LongLineTotalKey, -1) : -1;
        counts[LongLineTotalKey] = over200 <= recorded && over200 >= recorded - LongLineSlack ? recorded : over200;
        ArchitectureScan.AssertCountRatchet(counts, lines, baseline, WriteBaselineEnvVar, "LongLines");
    }
}
