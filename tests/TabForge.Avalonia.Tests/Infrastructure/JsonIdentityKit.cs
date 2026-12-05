using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the byte-identity checks between the app's JSON options (source-generated metadata) and reflection-metadata copies of them, the
/// resolver every saved file was written with: same bytes, same reads, same metadata per type, and a value with every member set off its default.
/// Does not own: the options themselves (ProjectService, SettingsFileService, AudioDataFile, the JSON contexts).
/// Tests: SettingsJsonIdentityTests, ProjectJsonIdentityTests.
/// </summary>
internal static class JsonIdentityKit
{
    private const int MaxFillDepth = 9;

    /// <summary>A copy of <paramref name="options"/> on reflection metadata with <paramref name="modifiers"/>: the resolver before source generation.</summary>
    public static JsonSerializerOptions ReflectionCopy(JsonSerializerOptions options, params Action<JsonTypeInfo>[] modifiers)
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        foreach (var modifier in modifiers) resolver.Modifiers.Add(modifier);
        return new JsonSerializerOptions(options) { TypeInfoResolver = resolver };
    }

    public static JsonSerializerOptions PrivateOptions(Type owner, string field) =>
        owner.GetField(field, BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) as JsonSerializerOptions
        ?? throw new InvalidOperationException($"{owner.Name}.{field} is not a static JsonSerializerOptions field.");

    public static Action<JsonTypeInfo> PrivateModifier(Type owner, string method) =>
        owner.GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)?.CreateDelegate<Action<JsonTypeInfo>>()
        ?? throw new InvalidOperationException($"{owner.Name}.{method} is not a static modifier.");

    /// <summary>
    /// The production writer gives the reflection writer's bytes, and a value read by the production reader writes the same as one read by the
    /// reflection reader (both directions: read by one, written by the other).
    /// </summary>
    public static void AssertSameBytes(Type type, object value, JsonSerializerOptions write, JsonSerializerOptions writeReflection,
        JsonSerializerOptions? read = null, JsonSerializerOptions? readReflection = null)
    {
        read ??= write;
        readReflection ??= writeReflection;
        var expected = JsonSerializer.SerializeToUtf8Bytes(value, type, writeReflection);
        AssertEqual(expected, JsonSerializer.SerializeToUtf8Bytes(value, type, write), type, "written");
        var readBack = JsonSerializer.Deserialize(expected, type, readReflection);
        var reference = JsonSerializer.SerializeToUtf8Bytes(readBack, type, writeReflection);
        var readByProduction = JsonSerializer.Deserialize(expected, type, read);
        AssertEqual(reference, JsonSerializer.SerializeToUtf8Bytes(readByProduction, type, writeReflection), type, "read by production");
        AssertEqual(reference, JsonSerializer.SerializeToUtf8Bytes(readBack, type, write), type, "re-written by production");
    }

    private static void AssertEqual(byte[] expected, byte[] actual, Type type, string what)
    {
        if (expected.AsSpan().SequenceEqual(actual)) return;
        var at = 0;
        while (at < expected.Length && at < actual.Length && expected[at] == actual[at]) at++;
        var from = Math.Max(0, at - 120);
        string Around(byte[] bytes) => Encoding.UTF8.GetString(bytes, from, Math.Min(bytes.Length, at + 120) - from);
        Assert.Fail($"{type.Name} {what}: bytes differ at {at} ({expected.Length} vs {actual.Length} bytes).\n"
            + $"reflection: ...{Around(expected)}\nproduction: ...{Around(actual)}");
    }

    /// <summary>Every type reachable from <paramref name="root"/> has the same contract on both resolvers: members, order, accessors, converters, creators.</summary>
    public static void AssertSameMetadata(Type root, JsonSerializerOptions production, JsonSerializerOptions reflection)
    {
        var differences = new List<string>();
        var seen = new HashSet<Type>();
        var queue = new Queue<Type>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var type = queue.Dequeue();
            if (!seen.Add(type)) continue;
            var a = reflection.GetTypeInfo(type);
            JsonTypeInfo b;
            try { b = production.GetTypeInfo(type); }
            catch (NotSupportedException ex) { differences.Add($"{type}: not in the production resolver ({ex.Message})"); continue; }
            void Same(string what, object? x, object? y) { if (!Equals(x, y)) differences.Add($"{type}: {what}: reflection {x}, production {y}"); }
            Same("kind", a.Kind, b.Kind);
            Same("converter", ConverterFamily(a.Converter.GetType()), ConverterFamily(b.Converter.GetType()));
            Same("creator", a.CreateObject is null, b.CreateObject is null);
            Same("number handling", a.NumberHandling, b.NumberHandling);
            Same("unmapped members", a.UnmappedMemberHandling, b.UnmappedMemberHandling);
            Same("creation handling", a.PreferredPropertyObjectCreationHandling, b.PreferredPropertyObjectCreationHandling);
            Same("polymorphism", a.PolymorphismOptions is null, b.PolymorphismOptions is null);
            Same("element", a.ElementType, b.ElementType);
            Same("key", a.KeyType, b.KeyType);
            Same("members", string.Join(",", a.Properties.Select(p => p.Name)), string.Join(",", b.Properties.Select(p => p.Name)));
            foreach (var (p, q) in a.Properties.Zip(b.Properties))
            {
                var at = p.Name + " ";
                // An always-ignored member is never read or written; the generator types it as object and generates nothing below it.
                if (p.AttributeProvider?.GetCustomAttributes(typeof(JsonIgnoreAttribute), true) is { } ignores
                    && ignores.OfType<JsonIgnoreAttribute>().Any(i => i.Condition == JsonIgnoreCondition.Always))
                {
                    Same(at + "ignored", p.Get is null && p.Set is null, q.Get is null && q.Set is null);
                    continue;
                }
                Same(at + "type", p.PropertyType, q.PropertyType);
                Same(at + "getter", p.Get is null, q.Get is null);
                Same(at + "setter", p.Set is null, q.Set is null);
                Same(at + "should-serialize", p.ShouldSerialize is null, q.ShouldSerialize is null);
                Same(at + "required", p.IsRequired, q.IsRequired);
                Same(at + "extension data", p.IsExtensionData, q.IsExtensionData);
                Same(at + "order", p.Order, q.Order);
                Same(at + "number handling", p.NumberHandling, q.NumberHandling);
                Same(at + "creation handling", p.ObjectCreationHandling, q.ObjectCreationHandling);
                Same(at + "converter", p.CustomConverter?.GetType(), q.CustomConverter?.GetType());
                Same(at + "get nullable", p.IsGetNullable, q.IsGetNullable);
                Same(at + "set nullable", p.IsSetNullable, q.IsSetNullable);
                Same(at + "constructor parameter", p.AssociatedParameter?.Name, q.AssociatedParameter?.Name);
                if (p.PropertyType == typeof(object)) differences.Add($"{type}: {p.Name} is typed object (its run-time type may be unknown to a context)");
                queue.Enqueue(p.PropertyType);
            }
            if (a.ElementType is { } element) queue.Enqueue(element);
            if (a.KeyType is { } key) queue.Enqueue(key);
        }
        Assert.True(differences.Count == 0, string.Join("\n", differences));
    }

    /// <summary>
    /// Reflection picks a typed converter for a constructor of up to four parameters ("Small...") where the generator always uses the general one;
    /// both bind the same parameters (compared per member), so they count as one.
    /// </summary>
    private static string ConverterFamily(Type converter) =>
        converter.Name.Contains("ObjectWithParameterizedConstructorConverter", StringComparison.Ordinal) ? "parameterized constructor" : converter.ToString();

    /// <summary><paramref name="value"/> with every serialised member set off its default (collections get one filled item), driven by the reflection metadata.</summary>
    public static T Filled<T>(T value, JsonSerializerOptions reflection) where T : class
    {
        Fill(value, reflection, 0);
        return value;
    }

    private static void Fill(object target, JsonSerializerOptions options, int depth)
    {
        var info = options.GetTypeInfo(target.GetType());
        if (info.Kind != JsonTypeInfoKind.Object) return;
        foreach (var property in info.Properties)
        {
            if (property.Get is null) continue;
            var current = property.Get(target);
            if (!TryMake(property.PropertyType, current, property.Name, options, depth + 1, out var made) || property.Set is null) continue;
            try { property.Set(target, made); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or FormatException) { }   // a setter that refuses the value keeps its own
        }
    }

    private static bool TryMake(Type type, object? current, string name, JsonSerializerOptions options, int depth, out object? made)
    {
        made = null;
        if (Nullable.GetUnderlyingType(type) is { } inner) return TryMake(inner, current ?? Activator.CreateInstance(inner), name, options, depth, out made);
        if (type == typeof(string)) { made = "x" + name; return true; }
        if (type == typeof(bool)) { made = current is not true; return true; }
        if (type == typeof(char)) { made = 'y'; return true; }
        if (type == typeof(Guid)) { made = new Guid("0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0"); return true; }
        if (type == typeof(DateTime)) { made = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc); return true; }
        if (type == typeof(TimeSpan)) { made = TimeSpan.FromSeconds(3.5); return true; }
        if (type.IsEnum)
        {
            foreach (var value in Enum.GetValues(type)) if (!value.Equals(current)) { made = value; return true; }
            return false;
        }
        if (type.IsPrimitive || type == typeof(decimal))
        {
            try { made = Convert.ChangeType(Convert.ToDouble(current ?? 0, CultureInfo.InvariantCulture) + 1, type, CultureInfo.InvariantCulture); return true; }
            catch (OverflowException) { return false; }
        }
        if (depth > MaxFillDepth) return false;
        var info = options.GetTypeInfo(type);
        switch (info.Kind)
        {
            case JsonTypeInfoKind.Enumerable when info.ElementType is { } element:
                if (!TryMake(element, element.IsValueType ? Activator.CreateInstance(element) : null, name, options, depth + 1, out var item)) return false;
                if (type.IsArray) { var array = Array.CreateInstance(element, 1); array.SetValue(item, 0); made = array; return true; }
                var list = current as IList is { IsReadOnly: false, IsFixedSize: false } open ? open
                    : type.IsAssignableFrom(typeof(List<>).MakeGenericType(element)) ? (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!
                    : info.CreateObject?.Invoke() as IList;
                if (list is null) return false;
                list.Add(item);
                made = list;
                return true;
            case JsonTypeInfoKind.Dictionary when info.KeyType is { } keyType && info.ElementType is { } valueType:
                if (!TryMake(keyType, keyType.IsValueType ? Activator.CreateInstance(keyType) : null, name, options, depth + 1, out var key) || key is null) return false;
                if (!TryMake(valueType, valueType.IsValueType ? Activator.CreateInstance(valueType) : null, name, options, depth + 1, out var entry)) return false;
                var mapType = typeof(Dictionary<,>).MakeGenericType(keyType, valueType);
                var map = current as IDictionary is { IsReadOnly: false } openMap ? openMap
                    : type.IsAssignableFrom(mapType) ? (IDictionary)Activator.CreateInstance(mapType)! : null;
                if (map is null) return false;
                map[key] = entry;
                made = map;
                return true;
            case JsonTypeInfoKind.Object:
                var target = current ?? info.CreateObject?.Invoke();
                if (target is null) return false;
                Fill(target, options, depth);
                made = target;
                return true;
            default:
                return false;
        }
    }
}
