using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Biofactory.Modframework;

public sealed class RegisteredContent
{
    public RegisteredContent(ContentAddress address, int id, object data, string? source = null)
    {
        Address = address;
        Id = id;
        Data = data;
        Source = source;
    }

    public ContentAddress Address { get; }
    public int Id { get; }
    public object Data { get; }
    public string? Source { get; }
    public string Owner => Address.Key.Substring(0, Address.Key.IndexOf(':'));
}

public sealed class RegistrySnapshot
{
    private readonly Dictionary<(ContentKind Kind, int Id), RegisteredContent> entries = new();
    private readonly Dictionary<ContentAddress, int> keys = new();

    public IEnumerable<RegisteredContent> Entries => entries.Values;

    public RegisteredContent? Find(ContentKind kind, string key) =>
        keys.TryGetValue(new ContentAddress(kind, key), out var id) ? Find(kind, id) : null;

    public RegisteredContent? Find(ContentKind kind, int id) =>
        entries.TryGetValue((kind, id), out var entry) ? entry : null;

    internal void Set(RegisteredContent entry)
    {
        keys[entry.Address] = entry.Id;
        entries[(entry.Address.Kind, entry.Id)] = entry;
    }

    internal RegistrySnapshot Copy()
    {
        var copy = new RegistrySnapshot();
        foreach (var entry in entries)
            copy.entries.Add(entry.Key, entry.Value);
        foreach (var alias in keys)
            copy.keys.Add(alias.Key, alias.Value);
        return copy;
    }
}

public sealed class RegistryResult
{
    internal RegistryResult(RegistrySnapshot snapshot, IReadOnlyList<string> active, IReadOnlyList<ModDiagnostic> diagnostics)
    {
        Snapshot = snapshot;
        ActiveModIds = active;
        Diagnostics = diagnostics;
    }

    public RegistrySnapshot Snapshot { get; }
    public IReadOnlyList<string> ActiveModIds { get; }
    public IReadOnlyList<ModDiagnostic> Diagnostics { get; }
}

public static class ContentRegistry
{
    // FNV-1a over the qualified, typed key. Keep these domains and the bit mask stable across releases.
    public static int GenerateId(ContentAddress address)
    {
        var domain = address.Kind switch
        {
            ContentKind.Item => "item",
            ContentKind.Recipe => "recipe",
            ContentKind.Tech => "tech",
            ContentKind.Organ => "organ",
            ContentKind.RecipeExtension => "recipe-extension",
            _ => throw new ArgumentOutOfRangeException(nameof(address))
        };
        uint hash = 2166136261;
        foreach (var value in Encoding.UTF8.GetBytes($"{domain}:{address.Key}"))
            hash = unchecked((hash ^ value) * 16777619);
        return (int)((hash & 0x3fffffffu) | 0x40000000u);
    }

    public static RegistryResult Resolve(IEnumerable<RegisteredContent> vanilla, IEnumerable<ModContent> mods,
        ISet<string> disabled, Version frameworkVersion,
        Func<RegistrySnapshot, RegisteredContent, string?>? validate = null)
    {
        var diagnostics = new List<ModDiagnostic>();
        var candidates = new SortedDictionary<string, ModContent>(StringComparer.Ordinal);
        foreach (var group in mods.GroupBy(mod => mod.Manifest.Id, StringComparer.Ordinal))
        {
            if (group.Count() == 1)
                candidates.Add(group.Key, group.Single());
            else
                diagnostics.Add(new ModDiagnostic(group.Key, DiagnosticSeverity.Error, "More than one mod uses this ID."));
        }

        var order = new List<ModContent>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);

        bool Visit(string id)
        {
            if (visited.Contains(id))
                return order.Any(mod => mod.Manifest.Id == id);
            if (disabled.Contains(id) || !candidates.TryGetValue(id, out var mod))
                return false;
            if (!visiting.Add(id))
            {
                diagnostics.Add(new ModDiagnostic(id, DiagnosticSeverity.Error, "Dependency cycle."));
                return false;
            }

            var manifest = mod.Manifest;
            var compatible = (manifest.MinFrameworkVersion == null || frameworkVersion >= manifest.MinFrameworkVersion) &&
                (manifest.MaxFrameworkVersionExclusive == null || frameworkVersion < manifest.MaxFrameworkVersionExclusive);
            if (!compatible)
                diagnostics.Add(new ModDiagnostic(id, DiagnosticSeverity.Error, $"Framework {frameworkVersion} is outside the supported version range."));
            if (compatible)
            {
                foreach (var dependency in manifest.Dependencies.OrderBy(value => value, StringComparer.Ordinal))
                {
                    if (Visit(dependency))
                        continue;
                    diagnostics.Add(new ModDiagnostic(id, DiagnosticSeverity.Error, $"Dependency '{dependency}' is unavailable."));
                    compatible = false;
                }
            }

            visiting.Remove(id);
            visited.Add(id);
            if (compatible)
                order.Add(mod);
            return compatible;
        }

        foreach (var id in candidates.Keys)
            Visit(id);

        var snapshot = new RegistrySnapshot();
        foreach (var entry in vanilla)
            snapshot.Set(entry);
        var active = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mod in order)
        {
            var owner = mod.Manifest.Id;
            if (mod.Manifest.Dependencies.Any(dependency => !active.Contains(dependency)))
            {
                diagnostics.Add(new ModDiagnostic(owner, DiagnosticSeverity.Error, "A dependency failed content validation."));
                continue;
            }

            var trial = snapshot.Copy();
            var staged = new Dictionary<(ContentKind Kind, int Id), RegisteredContent>();
            var local = new List<ModDiagnostic>();
            var declaredKeys = new HashSet<ContentAddress>();
            try
            {
                foreach (var definition in mod.Definitions)
                {
                    var address = new ContentAddress(definition.Kind, ContentKeys.Qualify(owner, definition.Key));
                    if (!declaredKeys.Add(address))
                        throw Invalid(definition.Source, $"'{address}' is defined more than once.");

                    RegisteredContent? target = null;
                    if (definition.Replaces != null)
                    {
                        target = trial.Find(definition.Kind, ContentKeys.Qualify(owner, definition.Replaces));
                        if (target == null)
                            throw Invalid(definition.Source, $"Replacement target '{definition.Replaces}' is unavailable.");
                        if (definition.NumericId is int explicitId && explicitId != target.Id ||
                            definition.PreviousNumericId is int previousId && previousId != target.Id)
                            throw Invalid(definition.Source, $"Replacement target '{definition.Replaces}' already uses ID {target.Id}.");
                    }
                    if (definition.NumericId is int current && definition.PreviousNumericId is int previous && current != previous)
                        throw Invalid(definition.Source, "An ID migration must preserve the previous numeric ID.");
                    var id = target?.Id ?? definition.NumericId ?? definition.PreviousNumericId ?? GenerateId(address);
                    if (id == 0)
                        throw Invalid(definition.Source, $"Invalid {definition.Kind} ID {id}.");
                    var replaced = trial.Find(definition.Kind, id);
                    if (replaced != null)
                    {
                        var severity = target == null ? DiagnosticSeverity.Warning : DiagnosticSeverity.Info;
                        local.Add(new ModDiagnostic(owner, severity, $"{address} replaces {replaced.Address} (ID {id})."));
                    }
                    var entry = new RegisteredContent(address, id, definition.Data, definition.Source);
                    trial.Set(entry);
                    staged[(definition.Kind, id)] = entry;
                }

                if (validate != null)
                {
                    foreach (var entry in staged.Values)
                    {
                        var error = validate(trial, entry);
                        if (error != null)
                            throw Invalid(entry.Source, $"{entry.Address}: {error}");
                    }
                }
            }
            catch (ArgumentException error)
            {
                diagnostics.Add(new ModDiagnostic(owner, DiagnosticSeverity.Error, error.Message));
                continue;
            }

            active.Add(owner);
            diagnostics.AddRange(local);
            snapshot = trial;
        }

        return new RegistryResult(snapshot, order.Select(mod => mod.Manifest.Id).Where(active.Contains).ToArray(), diagnostics);
    }

    private static ArgumentException Invalid(string? source, string message) =>
        new(source == null ? message : $"{source}: {message}");
}
