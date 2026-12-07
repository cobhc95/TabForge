using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization.Metadata;
using TabForge.Documents;
using TabForge.Models;
using TabForge.Presets.FullDemoSong;
using TabForge.Services.Project;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the sweep that keeps the unsaved mark's chunk compare as complete as the content hash: every property the hash serialises, of the song, a
/// track and every object they hold (found from the hash's own type information, not from a list kept here), is changed and put back, and each
/// list and dictionary gains an entry, loses one and is reordered; after every step the document must answer exactly as the hash does. A property
/// added to the model later is swept without a change here; a kind of value the sweep cannot change fails it.
/// Does not own: the single cases with their reasons (SongDocumentUnsavedMarkTests), the save flow.
/// Tests: this class.
/// </summary>
public sealed class SongDocumentUnsavedSweepTests
{
    private readonly SongDocument _document;
    private byte[] _cleanHash;
    private readonly HashSet<(bool InBar, Type Owner, string Name)> _sites = new();
    private readonly HashSet<object> _onPath = new(ReferenceEqualityComparer.Instance);
    private readonly NullabilityInfoContext _nullability = new();
    private readonly List<string> _swept = new(), _unseen = new(), _rebased = new(), _refused = new(), _hashed = new(), _notReordered = new(), _computed = new(), _brokenByHash = new();
    private int _checks;

    public SongDocumentUnsavedSweepTests()
    {
        var project = FullDemoSongFactory.Create();
        foreach (var track in project.Tracks)   // two bars a track keep each check short; the sweep makes the objects the song lacks itself
            if (track.Measures.Count > 2) track.Measures.RemoveRange(2, track.Measures.Count - 2);
        _document = new SongDocument(() => null) { Project = project };
        _document.MarkClean();
        _cleanHash = ProjectService.ContentHash(project);
    }

    [Fact]
    public void EveryPropertyTheHashWritesOfTheSongItsTracksAndTheirObjectsAnswersAsTheHash()
    {
        Walk(_document.Project, typeof(SongProject), inBar: false);

        var output = TestContext.Current.TestOutputHelper;
        output?.WriteLine($"checks={_checks} properties={_swept.Count}");
        output?.WriteLine("SWEPT: " + string.Join(", ", _swept));
        output?.WriteLine("HASH DOES NOT SEE: " + string.Join(", ", _unseen));
        output?.WriteLine("SETTER REFUSED: " + string.Join(", ", _refused));
        output?.WriteLine("NOT PUT BACK (baseline taken again): " + string.Join(", ", _rebased));
        output?.WriteLine("ANSWERED BY THE HASH: " + string.Join(", ", _hashed));
        output?.WriteLine("READ-ONLY (computed): " + string.Join(", ", _computed));
        output?.WriteLine("NULL WHERE THE MODEL HOLDS NONE, ANSWERED BY THE HASH: " + string.Join(", ", _brokenByHash));
        output?.WriteLine("NOT REORDERED: " + string.Join(", ", _notReordered));

        // The sweep reached the song, the tracks and the bars, and the places the state chunks treat on their own.
        foreach (var expected in new[]
                 {
                     "SongProject.Title", "SongProject.Tracks", "SongProject.Mixer", "TrackModel.Name", "TrackModel.Measures", "TrackModel.AudioInput",
                     "TrackModel.MonitorInput", "TrackModel.MidiInputs", "bar MeasureModel.Cells", "bar TabCell.Notes", "bar TabNote.Fret"
                 })
            Assert.Contains(expected, _swept);
        Assert.True(_swept.Count >= 150, $"only {_swept.Count} properties were swept");
        Assert.Empty(_hashed);   // no change to a sound song needed the whole-song hash
        // What the sweep could not show is named here, so a new case is looked at instead of passing unseen.
        Assert.Equal(new[] { "SongProject.FormatVersion" }, _unseen);   // the compact form leaves the version out
        Assert.Equal(new[] { "AudioClip.LengthSec", "AudioClip.EndSec" }, _computed);
        Assert.Equal(new[] { "SongProject.Mixer" }, _refused);   // the setter takes no null
        Assert.Empty(_rebased);
        Assert.Empty(_notReordered);
        Assert.Equal(new[] { "TrackModel.Measures", "SongProject.Tracks" }, _brokenByHash);   // null and empty look alike in the chunks
    }

    // ---------- the answer ----------

    private bool Check(string what)
    {
        _document.Project.BumpEditVersion();
        var hashes = _document.HashCount;
        var unsaved = !ProjectService.ContentHash(_document.Project).AsSpan().SequenceEqual(_cleanHash);
        var answer = _document.HasUnsavedChanges;
        Assert.True(unsaved == answer, $"{what}: the hash says unsaved={unsaved}, the document says {answer}");
        if (_document.HashCount != hashes) _hashed.Add(what);
        _checks++;
        return unsaved;
    }

    private void Changed(string what) { if (!Check(what)) _unseen.Add(what); }

    // After a change is put back the song must be clean again. A setter that changed more than its own property leaves it unsaved (by both
    // answers, checked above): the baseline is then taken again, so the sweep goes on from a clean song.
    private void Back(string what)
    {
        if (!Check(what + " back")) return;
        _rebased.Add(what);
        Rebase(what);
    }

    // The song as it is now becomes the clean baseline: an object the sweep made is then walked from a clean song, where one changed property
    // is the only difference.
    private void Rebase(string what)
    {
        _document.MarkClean();
        _cleanHash = ProjectService.ContentHash(_document.Project);
        Assert.False(Check(what + " after a new baseline"));
    }

    // ---------- the walk ----------

    private static JsonTypeInfoKind KindOf(Type type) => ProjectService.HashedTypeInfo(Nullable.GetUnderlyingType(type) ?? type).Kind;

    private void Walk(object target, Type declared, bool inBar)
    {
        if (KindOf(declared) != JsonTypeInfoKind.Object || !_onPath.Add(target)) return;
        try
        {
            inBar |= target is MeasureModel;
            foreach (var json in ProjectService.HashedTypeInfo(declared).Properties)
            {
                if (json.Get is null) continue;   // never written ([JsonIgnore]): not content
                var property = json.AttributeProvider as PropertyInfo ?? declared.GetProperty(json.Name);
                Assert.True(property is not null, $"{declared.Name}.{json.Name}: the hash writes it, the sweep cannot find it");
                if (!_sites.Add((inBar, declared, property!.Name))) continue;
                var what = (inBar ? "bar " : "") + declared.Name + "." + property.Name;
                _swept.Add(what);
                Sweep(target, property, inBar, what);
            }
        }
        finally { _onPath.Remove(target); }
    }

    private void Sweep(object target, PropertyInfo property, bool inBar, string what)
    {
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        var before = property.GetValue(target);
        var settable = property.SetMethod is not null;
        var nullable = type != property.PropertyType ||
                       (!type.IsValueType && _nullability.Create(property).WriteState == NullabilityState.Nullable);
        bool Set(object? value)
        {
            try { property.SetValue(target, value); return true; }
            catch (TargetInvocationException) { _refused.Add(what); return false; }
        }

        if (KindOf(type) == JsonTypeInfoKind.None)
        {
            if (!settable) { _computed.Add(what); return; }   // worked out from other properties, which are swept themselves
            foreach (var variant in Variants(type, before, nullable, what))
                if (Set(variant)) Changed(what);
            Set(before);
            Back(what);
            Broken(type, before, nullable, Set, what);
            return;
        }

        var held = before;
        if (held is null)
        {
            Assert.True(settable, $"{what}: null and nothing can set it");
            held = NewEntry(type, what)!;
            if (!Set(held)) return;
            Changed(what + " (made)");
            Rebase(what);
        }
        switch (KindOf(type))
        {
            case JsonTypeInfoKind.Object: Walk(held, type, inBar); break;
            case JsonTypeInfoKind.Enumerable: SweepCollection(held, type, Set, settable, inBar, what); break;
            case JsonTypeInfoKind.Dictionary: SweepDictionary((IDictionary)held, type, inBar, what); break;
        }
        if (before is null) { Set(null); Changed(what + " (null again)"); Rebase(what); }
        else if (nullable && settable && Set(null)) { Changed(what + " (null)"); Set(before); Back(what); }
        else if (settable) Broken(type, before, nullable, Set, what);
    }

    // A null where the model never holds one (a broken song): the hash still writes it, so the document must still answer as the hash does,
    // by its own compare or by falling back to the hash.
    private void Broken(Type type, object? before, bool nullable, Func<object?, bool> set, string what)
    {
        if (type.IsValueType || nullable || before is null || !set(null)) return;
        var hashes = _hashed.Count;
        Check(what + " (broken: null)");
        if (_hashed.Count != hashes) { _hashed.RemoveAt(_hashed.Count - 1); _brokenByHash.Add(what); }
        set(before);
        Back(what);
    }

    private void SweepCollection(object collection, Type type, Func<object?, bool> set, bool settable, bool inBar, string what)
    {
        if (collection is Array array)
        {
            Assert.True(settable, $"{what}: an array nothing can set");
            var element = type.GetElementType()!;
            var longer = Array.CreateInstance(element, array.Length + 1);
            array.CopyTo(longer, 0);
            longer.SetValue(NewEntry(element, what), array.Length);
            if (set(longer)) Changed(what + " (longer)");
            set(array);
            Back(what);
            return;
        }
        if (collection is HashSet<string> names)
        {
            names.Add("an added entry");
            Changed(what + " (add)");
            names.Remove("an added entry");
            Back(what);
            return;
        }
        Assert.True(collection is IList, $"{what}: no change is defined for a {type.Name}");
        var list = (IList)collection;
        var of = type.GetGenericArguments()[0];

        var wasEmpty = list.Count == 0;
        if (!wasEmpty && list[0] is { } first) WalkEntry(first, of, inBar, what);
        var added = NewEntry(of, what);
        list.Add(added);
        Changed(what + " (add)");
        var other = added;
        if (wasEmpty)
        {
            Rebase(what);   // the made entry is walked from a clean song
            if (added is not null) WalkEntry(added, of, inBar, what);
            other = SecondEntry(of, what);
            list.Add(other);
            Changed(what + " (add a second)");
        }

        // Reorder: the first and the last entry change places; the last one is given a value of its own so the hash can see it.
        MakeDistinct(other, of, out var undoDistinct);
        (list[0], list[^1]) = (list[^1], list[0]);
        if (!Check(what + " (reorder)")) _notReordered.Add(what);
        (list[0], list[^1]) = (list[^1], list[0]);
        undoDistinct?.Invoke();

        list.RemoveAt(list.Count - 1);
        Back(what);
        var removed = list[0];
        list.RemoveAt(0);
        Changed(what + " (remove)");
        if (wasEmpty) { Rebase(what); return; }
        list.Insert(0, removed);
        Back(what);
    }

    private void WalkEntry(object entry, Type of, bool inBar, string what)
    {
        of = Nullable.GetUnderlyingType(of) ?? of;
        switch (KindOf(of))
        {
            case JsonTypeInfoKind.Object: Walk(entry, of, inBar); break;
            case JsonTypeInfoKind.Enumerable when !_sites.Add((inBar, of, what)): break;
            case JsonTypeInfoKind.Enumerable: SweepCollection(entry, of, _ => false, false, inBar, what + "[]"); break;
            case JsonTypeInfoKind.Dictionary when _sites.Add((inBar, of, what)): SweepDictionary((IDictionary)entry, of, inBar, what + "[]"); break;
        }
    }

    private void SweepDictionary(IDictionary dictionary, Type type, bool inBar, string what)
    {
        var (keyType, valueType) = (type.GetGenericArguments()[0], type.GetGenericArguments()[1]);
        foreach (var existing in dictionary.Values.Cast<object?>().Take(1).ToList())
            if (existing is not null) WalkEntry(existing, valueType, inBar, what);
        var key = NewEntry(keyType, what)!;
        Assert.False(dictionary.Contains(key), $"{what}: the added key is already there");
        var value = NewEntry(valueType, what);
        dictionary.Add(key, value);
        Changed(what + " (add)");
        if (value is not null && KindOf(valueType) != JsonTypeInfoKind.None)
        {
            Rebase(what);
            WalkEntry(value, valueType, inBar, what);
            dictionary.Remove(key);
            Changed(what + " (remove)");
            Rebase(what);
            return;
        }
        dictionary.Remove(key);
        Back(what);
    }

    // ---------- values ----------

    // Other values for a plain property (a different one first, then null where the property allows it).
    private static IEnumerable<object?> Variants(Type type, object? before, bool nullable, string what)
    {
        if (type == typeof(bool)) yield return !(bool)(before ?? false);
        else if (type == typeof(string)) yield return (string?)before + "x";
        else if (type == typeof(double) || type == typeof(float) || type == typeof(decimal))
            yield return Convert.ChangeType(Convert.ToDouble(before ?? 0.0) + 0.25, type);
        else if (type.IsPrimitive) yield return Convert.ChangeType(Convert.ToInt64(before ?? 0) + 1, type);
        else if (type.IsEnum) yield return Enum.ToObject(type, Convert.ToInt64(before ?? Enum.ToObject(type, 0)) + 1);
        else if (type == typeof(Guid)) yield return Guid.NewGuid();
        else if (type == typeof(DateTime)) yield return ((DateTime?)before ?? DateTime.UnixEpoch).AddDays(1);
        else if (type == typeof(DateTimeOffset)) yield return ((DateTimeOffset?)before ?? DateTimeOffset.UnixEpoch).AddDays(1);
        else if (type == typeof(TimeSpan)) yield return ((TimeSpan?)before ?? TimeSpan.Zero) + TimeSpan.FromSeconds(1);
        else if (type == typeof(byte[])) yield return ((byte[]?)before ?? Array.Empty<byte>()).Append((byte)7).ToArray();
        else Assert.Fail($"{what}: no change is defined for a {type.Name}; add one so the property is swept");
        if (nullable && before is not null) yield return null;
    }

    private static object? NewEntry(Type type, string what)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string)) return "an added entry";
        if (type == typeof(Guid)) return Guid.NewGuid();
        if (type.IsEnum) return Enum.ToObject(type, 1);
        if (type.IsPrimitive) return Convert.ChangeType(type == typeof(bool) ? 1 : 77, type);
        if (type == typeof(double) || type == typeof(decimal)) return Convert.ChangeType(77.5, type);
        if (type.IsArray) return Array.CreateInstance(type.GetElementType()!, 0);
        // A record without an empty constructor is made through its shortest one, from made values.
        var constructor = type.GetConstructors().OrderBy(c => c.GetParameters().Length).FirstOrDefault();
        Assert.True(constructor is not null, $"{what}: no way to make a {type.Name}; add one so the list is swept");
        return constructor!.Invoke(constructor.GetParameters().Select(p => NewEntry(p.ParameterType, what)).ToArray());
    }

    private static object? SecondEntry(Type type, string what)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string)) return "a second entry";
        if (type.IsPrimitive && type != typeof(bool)) return Convert.ChangeType(78, type);
        if (type == typeof(double) || type == typeof(decimal)) return Convert.ChangeType(78.5, type);
        return NewEntry(type, what);
    }

    // Gives an added object entry a value of its own, so a reorder with an equal-looking neighbour shows; undo puts it back.
    private static bool MakeDistinct(object? entry, Type of, out Action? undo)
    {
        undo = null;
        if (entry is null || KindOf(of) != JsonTypeInfoKind.Object) return false;
        foreach (var json in ProjectService.HashedTypeInfo(of).Properties)
        {
            if ((json.AttributeProvider as PropertyInfo ?? of.GetProperty(json.Name)) is not { SetMethod: not null } property) continue;
            var type = property.PropertyType;
            var before = property.GetValue(entry);
            object? other = type == typeof(int) ? (int)before! + 3 : type == typeof(double) ? (double)before! + 0.5
                : type == typeof(string) ? before + "y" : type == typeof(bool) ? !(bool)before! : null;
            if (other is null) continue;
            try { property.SetValue(entry, other); }
            catch (TargetInvocationException) { continue; }
            undo = () => property.SetValue(entry, before);
            return true;
        }
        return false;
    }
}
