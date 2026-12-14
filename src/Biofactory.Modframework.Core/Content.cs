using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Biofactory.Modframework;

public enum ContentKind
{
    Item,
    Recipe,
    Tech,
    Organ,
    RecipeExtension
}

public readonly struct ContentAddress : IEquatable<ContentAddress>
{
    public ContentAddress(ContentKind kind, string key)
    {
        Kind = kind;
        Key = key ?? throw new ArgumentNullException(nameof(key));
    }

    public ContentKind Kind { get; }
    public string Key { get; }

    public bool Equals(ContentAddress other) => Kind == other.Kind && StringComparer.Ordinal.Equals(Key, other.Key);
    public override bool Equals(object? obj) => obj is ContentAddress other && Equals(other);
    public override int GetHashCode() => (Kind, Key).GetHashCode();
    public override string ToString() => $"{Kind.ToString().ToLowerInvariant()} {Key}";
}

public sealed class LocalText
{
    private readonly Dictionary<string, string> translations;

    public LocalText(string english) : this(new Dictionary<string, string> { ["en"] = english }) { }

    public LocalText(IReadOnlyDictionary<string, string> translations)
    {
        this.translations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var translation in translations)
        {
            if (string.IsNullOrWhiteSpace(translation.Key) || string.IsNullOrWhiteSpace(translation.Value))
                throw new ArgumentException("Locale codes and translations must contain text.", nameof(translations));
            this.translations.Add(translation.Key.Replace('_', '-'), translation.Value);
        }
        if (!this.translations.ContainsKey("en"))
            throw new ArgumentException("A translation map requires an English (en) entry.", nameof(translations));
    }

    public string Resolve(string? locale)
    {
        var candidate = locale?.Replace('_', '-');
        while (!string.IsNullOrEmpty(candidate))
        {
            if (translations.TryGetValue(candidate, out var value))
                return value;
            var separator = candidate.LastIndexOf('-');
            candidate = separator > 0 ? candidate.Substring(0, separator) : null;
        }
        return translations["en"];
    }

    public static implicit operator LocalText(string english) => new(english);
}

public static class ContentKeys
{
    private static readonly Regex Part = new(@"\A[a-z0-9][a-z0-9._-]*\z", RegexOptions.CultureInvariant);

    public static bool IsPart(string? value) => value != null && Part.IsMatch(value);

    public static bool IsQualified(string? value)
    {
        if (value == null)
            return false;
        var separator = value.IndexOf(':');
        return separator > 0 && IsPart(value.Substring(0, separator)) && IsPart(value.Substring(separator + 1));
    }

    public static string Qualify(string owner, string key)
    {
        if (IsQualified(key))
            return key;
        if (IsPart(owner) && IsPart(key))
            return $"{owner}:{key}";
        throw new ArgumentException($"Invalid content key '{key}'.");
    }
}

public sealed class ModManifest
{
    public ModManifest(string id, string name, Version version, params string[] dependencies)
    {
        if (!ContentKeys.IsPart(id) || id == "vanilla")
            throw new ArgumentException($"Invalid mod ID '{id}'.", nameof(id));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("A mod requires a name.", nameof(name));
        if (dependencies.Any(dependency => !ContentKeys.IsPart(dependency) || dependency == id))
            throw new ArgumentException("A mod dependency must be another mod ID.", nameof(dependencies));
        Id = id;
        Name = name;
        Version = version ?? throw new ArgumentNullException(nameof(version));
        Dependencies = Array.AsReadOnly(dependencies.Distinct(StringComparer.Ordinal).ToArray());
    }

    public string Id { get; }
    public string Name { get; }
    public Version Version { get; }
    public Version? MinFrameworkVersion { get; set; }
    public Version? MaxFrameworkVersionExclusive { get; set; }
    public IReadOnlyList<string> Dependencies { get; }
    private readonly Dictionary<string, (Version? Min, Version? MaxExclusive)> ranges = new(StringComparer.Ordinal);

    public void RequireVersion(string dependency, Version? minimum = null, Version? maximumExclusive = null)
    {
        if (!Dependencies.Contains(dependency))
            throw new ArgumentException($"'{dependency}' must be listed in dependencies.");
        if (minimum != null && maximumExclusive != null && minimum >= maximumExclusive)
            throw new ArgumentException($"Empty version range for '{dependency}'.");
        ranges[dependency] = (minimum, maximumExclusive);
    }

    internal bool Accepts(string id, Version version) => !ranges.TryGetValue(id, out var range) ||
        (range.Min == null || version >= range.Min) && (range.MaxExclusive == null || version < range.MaxExclusive);
}

public sealed class ContentDefinition
{
    public ContentDefinition(ContentKind kind, string key, object data)
    {
        if (!ContentKeys.IsPart(key))
            throw new ArgumentException($"Invalid local key '{key}'.", nameof(key));
        Kind = kind;
        Key = key;
        Data = data ?? throw new ArgumentNullException(nameof(data));
    }

    public ContentKind Kind { get; }
    public string Key { get; }
    public object Data { get; }
    public int? NumericId { get; set; }
    public int? PreviousNumericId { get; set; }
    public string? Replaces { get; set; }
    public string? Source { get; set; }
}

public sealed class ModContent
{
    public ModContent(ModManifest manifest, IEnumerable<ContentDefinition> definitions)
    {
        Manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        Definitions = definitions.ToArray();
    }

    public ModManifest Manifest { get; }
    public IReadOnlyList<ContentDefinition> Definitions { get; }
}

public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error
}

public sealed class ModDiagnostic
{
    public ModDiagnostic(string modId, DiagnosticSeverity severity, string message)
        : this(modId, severity, message, "general") { }

    public ModDiagnostic(string modId, DiagnosticSeverity severity, string message, string code)
    {
        Code = code;
        ModId = modId;
        Severity = severity;
        Message = message;
    }

    public string ModId { get; }
    public string Code { get; }
    public DiagnosticSeverity Severity { get; }
    public string Message { get; }
    public override string ToString() => $"[{ModId}] {Message}";
}
