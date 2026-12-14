using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Biofactory.Modframework;

internal static class JsonPacks
{
    private static readonly JsonLoadSettings LoadSettings = new() { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error };

    internal static void Load(string root, Action<ModRegistration> add, Action<ModDiagnostic> report)
    {
        if (!Directory.Exists(root))
            return;

        foreach (var manifestPath in Directory.EnumerateFiles(root, "manifest.json", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal))
        {
            var owner = Path.GetFileName(Path.GetDirectoryName(manifestPath)) ?? manifestPath;
            try
            {
                var manifest = Read(manifestPath);
                RequireSchema(manifest);
                owner = RequiredString(manifest, "id");
                var registration = new ModRegistration(new ModManifest(owner, RequiredString(manifest, "name"),
                    Version.Parse(RequiredString(manifest, "version")), Strings(manifest, "dependencies"))
                {
                    MinFrameworkVersion = OptionalVersion(manifest, "minFrameworkVersion"),
                    MaxFrameworkVersionExclusive = OptionalVersion(manifest, "maxFrameworkVersionExclusive")
                });
                if (manifest["dependencyVersions"] is { } ranges)
                    foreach (var dependency in RequireObject(ranges).Properties())
                    {
                        var range = RequireObject(dependency.Value);
                        registration.Manifest.RequireVersion(dependency.Name,
                            OptionalVersion(range, "min"), OptionalVersion(range, "maxExclusive"));
                    }
                var directory = Path.GetDirectoryName(manifestPath)!;
                foreach (var file in Strings(manifest, "content"))
                {
                    var path = PackPath(directory, file);
                    try
                    {
                        ReadContent(registration, directory, file, Read(path));
                    }
                    catch (Exception exception) when (IsInputError(exception))
                    {
                        throw new FormatException($"{file}: {exception.Message}", exception);
                    }
                }
                add(registration);
            }
            catch (Exception exception) when (IsInputError(exception))
            {
                report(new ModDiagnostic(owner, DiagnosticSeverity.Error, $"{manifestPath}: {exception.Message}"));
            }
        }
    }

    private static void ReadContent(ModRegistration mod, string directory, string file, JObject document)
    {
        foreach (var entry in Group(document, "products"))
        {
            var value = RequireObject(entry.Value);
            var product = new ProductDefinition(Text(value, "name")!, Sprite(directory, value, "sprite")!,
                RequiredString(value, "producer"), RequiredString(value, "requiresTech"));
            product.Item.Description = Text(value, "description", optional: true);
            product.Item.OwnsTexture = true;
            product.Item.Identifier = OptionalString(value, "identifier");
            product.Recipe.Inputs = Inputs(value, "inputs");
            product.Recipe.Duration = RequiredFloat(value, "durationSeconds");
            product.OutputAmount = OptionalInt(value, "outputAmount") ?? 1;
            product.ItemId = OptionalInt(value, "itemId");
            product.RecipeId = OptionalInt(value, "recipeId");
            product.ReplacesItem = OptionalString(value, "replacesItem");
            product.ReplacesRecipe = OptionalString(value, "replacesRecipe");
            mod.RegisterProduct(entry.Name, product, $"{file} {value.Path}");
        }

        foreach (var entry in Group(document, "recipes"))
        {
            var value = RequireObject(entry.Value);
            var recipe = new RecipeDefinition
            {
                Name = Text(value, "name", optional: true),
                Tech = OptionalString(value, "requiresTech"),
                Producer = OptionalString(value, "producer"),
                Inputs = Inputs(value, "inputs"),
                Outputs = Inputs(value, "outputs"),
                Duration = RequiredFloat(value, "durationSeconds"),
                InBuildMenu = OptionalBool(value, "inBuildMenu")
            };
            mod.Add(ContentKind.Recipe, entry.Name, recipe, OptionalInt(value, "id"),
                OptionalString(value, "replaces"), $"{file} {value.Path}");
        }

        foreach (var entry in Group(document, "techs"))
        {
            var value = RequireObject(entry.Value);
            var tech = new TechDefinition(Text(value, "name")!)
            {
                Description = Text(value, "description", optional: true),
                Icon = Sprite(directory, value, "sprite", optional: true),
                Prerequisites = Strings(value, "prerequisites"),
                ResearchRecipe = OptionalString(value, "researchRecipe"),
                ResearchInputs = Inputs(value, "researchInputs"),
                ResearchDuration = OptionalFloat(value, "researchDurationSeconds") ?? 1,
                Amount = OptionalInt(value, "amount") ?? 1,
                UiX = OptionalFloat(value, "x"),
                OwnsIcon = true,
                UiY = OptionalFloat(value, "y")
            };
            var definition = mod.RegisterTech(entry.Name, tech, $"{file} {value.Path}");
            definition.NumericId = OptionalInt(value, "id");
            definition.PreviousNumericId = OptionalInt(value, "previousId");
            definition.Replaces = OptionalString(value, "replaces");
        }

        foreach (var entry in Group(document, "recipeExtensions"))
        {
            var value = RequireObject(entry.Value);
            mod.ExtendRecipe(entry.Name, new RecipeExtension(RequiredString(value, "recipe"))
            {
                RequiresTech = OptionalString(value, "requiresTech"),
                AdditionalProducer = OptionalString(value, "additionalProducer")
            }, $"{file} {value.Path}");
        }

        foreach (var entry in Group(document, "organs"))
        {
            var value = RequireObject(entry.Value);
            var organ = new OrganDefinition(Text(value, "name")!, Sprite(directory, value, "sprite")!,
                RequiredString(value, "template"));
            organ.Item.Description = Text(value, "description", optional: true);
            organ.Item.OwnsTexture = true;
            organ.Item.Identifier = OptionalString(value, "identifier");
            organ.Recipe.Inputs = Inputs(value, "inputs");
            organ.Recipe.Tech = OptionalString(value, "requiresTech");
            organ.ItemId = OptionalInt(value, "itemId");
            organ.RecipeId = OptionalInt(value, "recipeId");
            organ.ReplacesItem = OptionalString(value, "replacesItem");
            organ.ReplacesRecipe = OptionalString(value, "replacesRecipe");
            mod.RegisterOrgan(entry.Name, organ, $"{file} {value.Path}");
        }
    }

    private static JObject Read(string file)
    {
        using var stream = File.OpenText(file);
        using var reader = new JsonTextReader(stream) { DateParseHandling = DateParseHandling.None, MaxDepth = 32 };
        return JObject.Load(reader, LoadSettings);
    }

    private static void RequireSchema(JObject value)
    {
        if (OptionalInt(value, "schemaVersion") != 1)
            throw Bad(value, "schemaVersion", "Expected schema version 1.");
    }

    private static IEnumerable<JProperty> Group(JObject value, string name) =>
        value[name] == null ? Enumerable.Empty<JProperty>() : RequireObject(value[name]!).Properties();

    private static JObject RequireObject(JToken token) =>
        token as JObject ?? throw new FormatException($"{token.Path}: Expected an object.");

    private static LocalText? Text(JObject value, string name, bool optional = false)
    {
        var token = value[name];
        if (token == null && optional)
            return null;
        if (token?.Type == JTokenType.String)
            return new LocalText(RequiredString(value, name));
        if (token is JObject map)
        {
            try
            {
                return new LocalText(map.Properties().ToDictionary(property => property.Name,
                    property => RequiredString(map, property.Name), StringComparer.OrdinalIgnoreCase));
            }
            catch (ArgumentException error)
            {
                throw Bad(value, name, error.Message);
            }
        }
        throw Bad(value, name, "Expected English text or a locale map.");
    }

    private static Func<Texture2D>? Sprite(string directory, JObject value, string name, bool optional = false)
    {
        var file = optional ? OptionalString(value, name) : RequiredString(value, name);
        if (file == null)
            return null;
        var path = PackPath(directory, file);
        if (!File.Exists(path))
            throw Bad(value, name, $"Sprite '{file}' does not exist.");
        return () =>
        {
            var bytes = File.ReadAllBytes(path);
            var texture = new Texture2D(2, 2);
            if (texture.LoadImage(bytes, markNonReadable: true))
                return texture;
            Object.Destroy(texture);
            throw new InvalidDataException($"{value.Path}.{name}: Could not read sprite '{file}'.");
        };
    }

    private static string PackPath(string directory, string path)
    {
        var full = Path.GetFullPath(Path.Combine(directory, path));
        var prefix = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (Path.IsPathRooted(path) || !full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new FormatException($"Asset path '{path}' must be relative to the pack folder.");
        return full;
    }

    private static IngredientDefinition[] Inputs(JObject value, string name) =>
        Array(value, name).Select(RequireObject).Select(entry =>
            new IngredientDefinition(RequiredString(entry, "item"),
                OptionalInt(entry, "amount") ?? throw Bad(entry, "amount", "Expected a positive integer."))).ToArray();

    private static IEnumerable<JToken> Array(JObject value, string name) =>
        value[name] == null ? Enumerable.Empty<JToken>() :
        value[name] as JArray ?? throw Bad(value, name, "Expected an array.");

    private static string[] Strings(JObject value, string name) => Array(value, name)
        .Select(token => token.Type == JTokenType.String && !string.IsNullOrWhiteSpace(token.Value<string>())
            ? token.Value<string>()! : throw new FormatException($"{token.Path}: Expected text.")).ToArray();

    private static string RequiredString(JObject value, string name) => OptionalString(value, name)
        ?? throw Bad(value, name, "Expected text.");

    private static string? OptionalString(JObject value, string name) => value[name] switch
    {
        null => null,
        { Type: JTokenType.String } token when !string.IsNullOrWhiteSpace(token.Value<string>()) => token.Value<string>(),
        _ => throw Bad(value, name, "Expected text.")
    };

    private static int? OptionalInt(JObject value, string name) => value[name] switch
    {
        null => null,
        { Type: JTokenType.Integer } token when int.TryParse(token.ToString(), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var number) => number,
        _ => throw Bad(value, name, "Expected an integer.")
    };

    private static bool OptionalBool(JObject value, string name) => value[name] switch
    {
        null => false,
        { Type: JTokenType.Boolean } token => token.Value<bool>(),
        _ => throw Bad(value, name, "Expected a boolean.")
    };

    private static float RequiredFloat(JObject value, string name) => OptionalFloat(value, name)
        ?? throw Bad(value, name, "Expected a number.");

    private static float? OptionalFloat(JObject value, string name) => value[name] switch
    {
        null => null,
        { Type: JTokenType.Float or JTokenType.Integer } token => token.Value<float>(),
        _ => throw Bad(value, name, "Expected a number.")
    };

    private static Version? OptionalVersion(JObject value, string name) =>
        OptionalString(value, name) is { } text ? Version.Parse(text) : null;

    private static FormatException Bad(JObject value, string name, string message) =>
        new($"{(value.Path.Length == 0 ? "" : value.Path + ".")}{name}: {message}");

    private static bool IsInputError(Exception error) =>
        error is IOException or UnauthorizedAccessException or ArgumentException or FormatException or JsonException or OverflowException;
}
