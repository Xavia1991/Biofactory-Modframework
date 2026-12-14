using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Biofactory.Simulation;
using Unity.Entities;
using UnityEngine;

namespace Biofactory.Modframework;

public sealed class IngredientDefinition
{
    public IngredientDefinition(string item, int amount)
    {
        Item = item;
        Amount = amount;
    }

    public static IngredientDefinition FromRecipeInput(int recipeId, int amount, int index = 0) =>
        new($"recipe {recipeId} input {index}", amount) { TemplateRecipeId = recipeId, TemplateInputIndex = index };

    internal int? TemplateRecipeId { get; private set; }
    internal int TemplateInputIndex { get; private set; }

    public string Item { get; }
    public int Amount { get; }
}

public sealed class ItemDefinition
{
    public ItemDefinition(LocalText name, Func<Texture2D> texture)
    {
        Name = name;
        Texture = texture;
    }

    public LocalText Name { get; }
    public LocalText? Description { get; set; }
    public Func<Texture2D> Texture { get; }
    public string? Identifier { get; set; }
    public string? CraftingRecipe { get; set; }
    public ItemCategory? Category { get; set; }
    public ItemSubCategory? Subcategory { get; set; }
    public bool ManagedOnly { get; set; }
    internal string? OrganTemplate { get; set; }
    internal bool OwnsTexture { get; set; }
}

public sealed class RecipeDefinition
{
    public string? Tech { get; set; }
    public string? Producer { get; set; }
    public LocalText? Name { get; set; }
    public IReadOnlyList<IngredientDefinition> Inputs { get; set; } = Array.Empty<IngredientDefinition>();
    public IReadOnlyList<IngredientDefinition> Outputs { get; set; } = Array.Empty<IngredientDefinition>();
    public float Duration { get; set; }
    public bool InBuildMenu { get; set; }
    public Func<BuildMenuUIController, TechTree, bool>? BuildAction { get; set; }
}

public sealed class ProductDefinition
{
    public ProductDefinition(LocalText name, Func<Texture2D> texture, string producer, string tech)
    {
        Item = new ItemDefinition(name, texture) { Category = ItemCategory.Processing, Subcategory = ItemSubCategory.Intermediate_Materials };
        Recipe = new RecipeDefinition { Producer = producer, Tech = tech };
    }

    public ItemDefinition Item { get; }
    public RecipeDefinition Recipe { get; }
    public int OutputAmount { get; set; } = 1;
    public int? ItemId { get; set; }
    public int? RecipeId { get; set; }
    public string? ReplacesItem { get; set; }
    public string? ReplacesRecipe { get; set; }
}

public sealed class TechDefinition
{
    public TechDefinition(LocalText name) => Name = name;

    public LocalText Name { get; }
    public LocalText? Description { get; set; }
    public Func<Texture2D>? Icon { get; set; }
    public IReadOnlyList<string> Prerequisites { get; set; } = Array.Empty<string>();
    public string? ResearchRecipe { get; set; }
    public IReadOnlyList<IngredientDefinition> ResearchInputs { get; set; } = Array.Empty<IngredientDefinition>();
    public float ResearchDuration { get; set; } = 1;
    public int Amount { get; set; } = 1;
    public float? UiX { get; set; }
    public float? UiY { get; set; }
    internal bool OwnsIcon { get; set; }
}

public sealed class OrganDefinition
{
    public OrganDefinition(LocalText name, Func<Texture2D> texture, string template)
    {
        Item = new ItemDefinition(name, texture);
        Recipe = new RecipeDefinition { InBuildMenu = true };
        Template = template;
    }

    public ItemDefinition Item { get; }
    public RecipeDefinition Recipe { get; }
    public string Template { get; }
    public int? ItemId { get; set; }
    public int? RecipeId { get; set; }
    public string? ReplacesItem { get; set; }
    public string? ReplacesRecipe { get; set; }
}

public sealed class RecipeExtension
{
    public RecipeExtension(string recipe) => Recipe = recipe;

    public string Recipe { get; }
    public string? RequiresTech { get; set; }
    public string? AdditionalProducer { get; set; }
}

public enum ActivationMode { Live, World }

public sealed class ModRegistration
{
    private readonly List<ContentDefinition> definitions = new();
    private readonly List<ModTest> tests = new();
    private readonly Dictionary<string, Action<bool>> optionalWorldBehaviors = new(StringComparer.Ordinal);

    internal ModRegistration(ModManifest manifest) => Manifest = manifest;

    public ModManifest Manifest { get; }
    internal ModContent Content => new(Manifest, definitions);
    internal IReadOnlyList<ModTest> Tests => tests;

    public void RegisterTest(string name, Action<ModTestContext> test, bool requiresWorld = true, float timeoutSeconds = 15)
    {
        if (test == null)
            throw new ArgumentNullException(nameof(test));
        RegisterTest(name, Run, requiresWorld, timeoutSeconds);

        IEnumerator Run(ModTestContext context)
        {
            test(context);
            yield break;
        }
    }

    public void RegisterTest(string name, Func<ModTestContext, IEnumerator> test, bool requiresWorld = true, float timeoutSeconds = 15)
    {
        if (tests.Any(registered => registered.Name == name))
            throw new ArgumentException($"A test named '{name}' is already registered.", nameof(name));
        tests.Add(new ModTest(name, test, requiresWorld, timeoutSeconds));
    }

    public Action<bool>? ActivateLiveBehavior { get; set; }
    public Action<bool>? ActivateWorldBehavior { get; set; }

    public void RegisterBehavior(ActivationMode mode, Action<bool> activate)
    {
        if (activate == null)
            throw new ArgumentNullException(nameof(activate));
        if (ActivateLiveBehavior != null || ActivateWorldBehavior != null)
            throw new InvalidOperationException("The mod already registered its primary behavior.");
        switch (mode)
        {
            case ActivationMode.Live: ActivateLiveBehavior = activate; break;
            case ActivationMode.World: ActivateWorldBehavior = activate; break;
            default: throw new ArgumentOutOfRangeException(nameof(mode));
        }
    }

    internal IReadOnlyDictionary<string, Action<bool>> OptionalWorldBehaviors => optionalWorldBehaviors;

    public void RegisterOptionalWorldBehavior(string name, Action<bool> activate)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Optional behavior requires a diagnostic name.", nameof(name));
        optionalWorldBehaviors.Add(name, activate ?? throw new ArgumentNullException(nameof(activate)));
    }

    public ContentDefinition RegisterItem(string key, ItemDefinition definition) => Add(ContentKind.Item, key, definition);
    public ContentDefinition RegisterRecipe(string key, RecipeDefinition definition) => Add(ContentKind.Recipe, key, definition);
    public ContentDefinition RegisterTech(string key, TechDefinition definition, string? source = null)
    {
        if (definition.ResearchRecipe == null)
        {
            definition.ResearchRecipe = $"tech.{key}.research";
            Add(ContentKind.Recipe, definition.ResearchRecipe, new RecipeDefinition
            {
                Name = definition.Name,
                Inputs = definition.ResearchInputs,
                Duration = definition.ResearchDuration
            }, source: source);
        }
        return Add(ContentKind.Tech, key, definition, source: source);
    }

    public ContentDefinition ExtendRecipe(string key, RecipeExtension extension, string? source = null) =>
        Add(ContentKind.RecipeExtension, key, extension, source: source);

    public void RegisterProduct(string key, ProductDefinition definition, string? source = null)
    {
        definition.Item.CraftingRecipe = key;
        definition.Recipe.Outputs = new[] { new IngredientDefinition(key, definition.OutputAmount) };
        Add(ContentKind.Item, key, definition.Item, definition.ItemId, definition.ReplacesItem, source);
        Add(ContentKind.Recipe, key, definition.Recipe, definition.RecipeId, definition.ReplacesRecipe, source);
    }

    public void RegisterOrgan(string key, OrganDefinition definition, string? source = null)
    {
        definition.Item.CraftingRecipe = key;
        definition.Recipe.Outputs = new[] { new IngredientDefinition(key, 1) };
        Add(ContentKind.Item, key, definition.Item, definition.ItemId, definition.ReplacesItem, source);
        Add(ContentKind.Recipe, key, definition.Recipe, definition.RecipeId, definition.ReplacesRecipe, source);
        definition.Item.OrganTemplate = definition.Template;
    }

    internal bool LiveOnly => definitions.Count == 0 && optionalWorldBehaviors.Count == 0 && ActivateWorldBehavior == null && ActivateLiveBehavior != null;

    internal ContentDefinition Add(ContentKind kind, string key, object data, int? id = null, string? replaces = null, string? source = null)
    {
        var entry = new ContentDefinition(kind, key, data) { NumericId = id, Replaces = replaces, Source = source };
        definitions.Add(entry);
        return entry;
    }
}

public static class ModFramework
{
    public const string PluginId = ExternalPluginPreferences.FrameworkId;
    public const string VersionString = "0.2.0";

    public static event Action<World>? WorldReady;
    public static event Action? WorldClosing;

    internal static void NotifyWorldReady(World world) => Notify(WorldReady, callback => callback(world));
    internal static void NotifyWorldClosing() => Notify(WorldClosing, callback => callback());

    private static void Notify<T>(T? handlers, Action<T> invoke) where T : Delegate
    {
        if (handlers == null)
            return;
        foreach (T handler in handlers.GetInvocationList())
        {
            try { invoke(handler); }
            catch (Exception error)
            {
                FrameworkPlugin.Instance.Report(new ModDiagnostic(PluginId, DiagnosticSeverity.Warning,
                    $"World event handler {handler.Method} failed: {error}", "world-event"));
            }
        }
    }

    public static void RegisterMod(ModManifest manifest, Action<ModRegistration> register)
    {
        var registration = new ModRegistration(manifest);
        register(registration);
        if (registration.ActivateLiveBehavior != null && !registration.LiveOnly)
            throw new ArgumentException("Live behavior requires a behavior-only mod without world features.");
        FrameworkPlugin.Instance.AddMod(registration);
    }

    public static Recipe? FindRecipe(string key) => FrameworkPlugin.Instance.Game.FindRecipe(key);
    public static Item? FindItem(string key) => FrameworkPlugin.Instance.Game.FindItem(key);
    public static Tech? FindTech(string key) => FrameworkPlugin.Instance.Game.FindTech(key);
}
