using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Biofactory.Simulation;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Biofactory.Modframework;

internal sealed class GameContent : IDisposable
{
    private static readonly AccessTools.FieldRef<IdAsset, int> AssetId = AccessTools.FieldRefAccess<IdAsset, int>("id");
    private static readonly AccessTools.FieldRef<DataRegistryManager, Dictionary<int, Recipe>> RecipeIndex =
        AccessTools.FieldRefAccess<DataRegistryManager, Dictionary<int, Recipe>>("recipesDict");
    private static readonly AccessTools.FieldRef<DataRegistryManager, Dictionary<int, Item>> ItemIndex =
        AccessTools.FieldRefAccess<DataRegistryManager, Dictionary<int, Item>>("itemsDict");
    private static readonly AccessTools.FieldRef<DataRegistryManager, Dictionary<string, Item>> IdentifierIndex =
        AccessTools.FieldRefAccess<DataRegistryManager, Dictionary<string, Item>>("itemsByName");
    private static readonly AccessTools.FieldRef<DataRegistryManager, Dictionary<TerrainBlock, Recipe>> BlockIndex =
        AccessTools.FieldRefAccess<DataRegistryManager, Dictionary<TerrainBlock, Recipe>>("blockRecipes");

    private readonly List<Object> owned = new();
    private readonly Dictionary<CraftingModuleRecipes, Recipe[]> menus = new();
    private readonly Dictionary<Tech, (Recipe[]? Recipes, Item[]? Modules, Tech[]? Dependencies)> unlocks = new();
    private readonly Dictionary<int, RecipeDefinition> recipeDefinitions = new();
    private readonly Dictionary<int, TechDefinition> techDefinitions = new();
    private readonly Dictionary<int, int> organTemplates = new();
    private readonly List<(int Producer, int Recipe)> additionalProducers = new();
    private readonly HashSet<int> extendedRecipes = new();
    private readonly HashSet<int> managedOnlyItems = new();
    private readonly Dictionary<int, Item> items = new();
    private readonly Dictionary<Item, Recipe> restoreItemRecipes = new();
    private readonly Dictionary<int, Recipe> recipes = new();
    private readonly Dictionary<int, Tech> techs = new();
    private FrameworkStrings? strings;
    private Action? restoreManaged;
    private RegistrySnapshot? snapshot;
    private EcsContent? ecs;

    internal RegistryResult? Result { get; private set; }
    internal IEnumerable<RegisteredContent> Catalog { get; private set; } = Array.Empty<RegisteredContent>();
    internal IReadOnlyDictionary<int, TechDefinition> NewTechs => techDefinitions;
    internal bool Applied => restoreManaged != null;

    internal Recipe? FindRecipe(string key) => Find(recipes, ContentKind.Recipe, key);
    internal Item? FindItem(string key) => Find(items, ContentKind.Item, key);
    internal Tech? FindTech(string key) => Find(techs, ContentKind.Tech, key);
    internal Tech? FindTech(int id) => techs.TryGetValue(id, out var tech) ? tech : null;

    private T? Find<T>(IReadOnlyDictionary<int, T> assets, ContentKind kind, string key) where T : class =>
        snapshot?.Find(kind, key) is { } entry && assets.TryGetValue(entry.Id, out var asset) ? asset : null;

    internal void Apply(DataRegistryManager manager, TechTree tree, ItemToModuleSystem modules,
        IEnumerable<ModContent> mods, ISet<string> disabled, Version version, Action<ModDiagnostic> report)
    {
        Dispose();
        var vanilla = new VanillaCatalog(manager, tree);
        Catalog = vanilla.Entries().ToArray();
        var excluded = new HashSet<string>(disabled, StringComparer.Ordinal);
        while (true)
        {
            var result = ContentRegistry.Resolve(Catalog, mods, excluded, version,
                (active, entry) => Validate(active, entry, modules));
            snapshot = result.Snapshot;
            foreach (var diagnostic in result.Diagnostics)
                report(diagnostic);
            try
            {
                strings = new FrameworkStrings();
                Prepare(result.Snapshot, vanilla);
                Publish(manager, tree);
                ecs = new EcsContent(modules, items, recipes, recipeDefinitions, additionalProducers, organTemplates, managedOnlyItems);
                ecs.Apply();
                Result = result;
                return;
            }
            catch (ContentLoadException exception)
            {
                Dispose();
                if (!excluded.Add(exception.ModId))
                    throw;
                report(new ModDiagnostic(exception.ModId, DiagnosticSeverity.Error, exception.Message));
            }
            catch
            {
                Dispose();
                throw;
            }
        }
    }

    private static string? Validate(RegistrySnapshot active, RegisteredContent entry, ItemToModuleSystem modules)
    {
        RegisteredContent? Reference(ContentKind kind, string key) => active.Find(kind, ContentKeys.Qualify(entry.Owner, key));
        var world = modules.World;
        bool CraftingProducer(string key)
        {
            var producer = Reference(ContentKind.Item, key);
            var againstTemplate = Reference(ContentKind.Organ, key);
            if (againstTemplate?.Data is string templateKey)
                producer = active.Find(ContentKind.Item, ContentKeys.Qualify(againstTemplate.Owner, templateKey));
            var prefabs = producer == null ? null : ItemToModuleSystem.GetModulesFromItem(producer.Id);
            return prefabs != null && prefabs.Count > 0 && prefabs.Where(prefab => prefab != Unity.Entities.Entity.Null)
                .Any() && prefabs.Where(prefab => prefab != Unity.Entities.Entity.Null)
                .All(prefab => world.EntityManager.HasComponent<CraftingComponent>(prefab) &&
                    world.EntityManager.HasBuffer<OutputSlot>(prefab));
        }
        switch (entry.Data)
        {
            case ItemDefinition item:
                var identifier = item.Identifier ?? entry.Address.Key;
                if (Encoding.UTF8.GetByteCount(identifier) > 61 || identifier.Length == 0)
                    return "identifier must contain between 1 and 61 UTF-8 bytes.";
                if (active.Entries.Any(other => other.Address.Kind == ContentKind.Item && other.Id != entry.Id &&
                    string.Equals(ItemIdentifier(other), identifier, StringComparison.Ordinal)))
                    return $"identifier '{identifier}' belongs to another item ID.";
                if (item.CraftingRecipe != null && Reference(ContentKind.Recipe, item.CraftingRecipe) == null)
                    return $"crafting recipe '{item.CraftingRecipe}' is unavailable.";
                return null;
            case RecipeDefinition recipe:
                if (recipe.Outputs.Count == 0 && (recipe.Producer != null || recipe.InBuildMenu))
                    return "a production or build recipe needs an output.";
                if (recipe.Tech != null && Reference(ContentKind.Tech, recipe.Tech) == null)
                    return $"requiresTech '{recipe.Tech}' is unavailable.";
                foreach (var ingredient in recipe.Inputs.Concat(recipe.Outputs))
                {
                    if (ingredient.Amount <= 0 || ResolveIngredient(active, entry.Owner, ingredient) == null)
                        return $"ingredient '{ingredient.Item}' must resolve to an item with a positive amount.";
                }
                if (recipe.Producer == null)
                    return null;
                if (float.IsNaN(recipe.Duration) || float.IsInfinity(recipe.Duration) || recipe.Duration <= 0)
                    return "durationSeconds must be positive and finite.";
                if (!CraftingProducer(recipe.Producer))
                    return $"producer '{recipe.Producer}' must have crafting prefabs with output slots.";
                if (recipe.Outputs.Count != 1)
                    return "a production recipe currently supports one output.";
                return null;
            case RecipeExtension extension:
                if (Reference(ContentKind.Recipe, extension.Recipe) == null)
                    return $"recipe '{extension.Recipe}' is unavailable.";
                if (extension.RequiresTech == null && extension.AdditionalProducer == null)
                    return "specify a tech or producer to extend this recipe.";
                if (extension.RequiresTech != null && Reference(ContentKind.Tech, extension.RequiresTech) == null)
                    return $"tech '{extension.RequiresTech}' is unavailable.";
                if (extension.AdditionalProducer != null && !CraftingProducer(extension.AdditionalProducer))
                    return $"producer '{extension.AdditionalProducer}' must have crafting prefabs with output slots.";
                return null;
            case TechDefinition tech:
                if (tech.Amount <= 0 || tech.Prerequisites.Any(key => Reference(ContentKind.Tech, key) == null))
                    return "tech needs a positive amount and resolvable prerequisites.";
                if (tech.ResearchRecipe != null && Reference(ContentKind.Recipe, tech.ResearchRecipe) == null)
                    return $"research recipe '{tech.ResearchRecipe}' is unavailable.";
                return null;
            case string template when entry.Address.Kind == ContentKind.Organ:
                var target = Reference(ContentKind.Item, template);
                if (target == null || target.Data is not Item || ItemToModuleSystem.GetModulesFromItem(target.Id) is not { Count: > 0 })
                    return $"template '{template}' needs existing vanilla module prefabs.";
                return null;
            default:
                return "unsupported content definition.";
        }
    }

    private static string ItemIdentifier(RegisteredContent item) => item.Data switch
    {
        Item vanilla => vanilla.GetIdentifier(),
        ItemDefinition definition => definition.Identifier ?? item.Address.Key,
        _ => item.Address.Key
    };

    private static int? ResolveIngredient(RegistrySnapshot active, string owner, IngredientDefinition ingredient)
    {
        if (ingredient.TemplateRecipeId is int templateId)
        {
            if (active.Find(ContentKind.Recipe, templateId)?.Data is Recipe template &&
                ingredient.TemplateInputIndex >= 0 && ingredient.TemplateInputIndex < template.input.Count)
                return template.input[ingredient.TemplateInputIndex].item.GetID();
            return null;
        }
        return active.Find(ContentKind.Item, ContentKeys.Qualify(owner, ingredient.Item))?.Id;
    }

    private void Prepare(RegistrySnapshot active, VanillaCatalog vanilla)
    {
        foreach (var entry in active.Entries)
        {
            try
            {
                switch (entry.Data)
                {
                    case Item item:
                        items.Add(entry.Id, item);
                        break;
                    case Recipe recipe:
                        recipes.Add(entry.Id, recipe);
                        break;
                    case Tech tech:
                        techs.Add(entry.Id, tech);
                        break;
                    case ItemDefinition definition:
                        items.Add(entry.Id, MakeItem(entry, definition, vanilla));
                        if (definition.ManagedOnly)
                            managedOnlyItems.Add(entry.Id);
                        break;
                    case RecipeDefinition definition:
                        recipes.Add(entry.Id, Allocate<Recipe>(entry));
                        recipeDefinitions.Add(entry.Id, definition);
                        break;
                    case TechDefinition definition:
                        techs.Add(entry.Id, MakeTech(entry, definition));
                        techDefinitions.Add(entry.Id, definition);
                        break;
                    case string template when entry.Address.Kind == ContentKind.Organ:
                        organTemplates.Add(Id(entry, ContentKind.Item, entry.Address.Key), Id(entry, ContentKind.Item, template));
                        break;
                }
            }
            catch (Exception exception) when (entry.Owner != "vanilla")
            {
                throw new ContentLoadException(entry, exception);
            }
        }
        foreach (var pair in organTemplates)
        {
            var definition = (ItemDefinition)active.Find(ContentKind.Item, pair.Key)!.Data;
            var organ = items[pair.Key];
            var template = items[pair.Value];
            organ.itemCategory = definition.Category ?? template.itemCategory;
            organ.itemSubCategory = definition.Subcategory ?? template.itemSubCategory;
        }
        foreach (var pair in recipes.ToArray())
        {
            if (recipeDefinitions.ContainsKey(pair.Key))
                continue;
            var recipe = pair.Value;
            var inputs = recipe.input.Select(Replace).ToList();
            var outputs = recipe.output.Select(Replace).ToList();
            var producer = recipe.moduleProducingThisRecipe;
            var requirement = recipe.requiredTech;
            if (inputs.Zip(recipe.input, (after, before) => after.item != before.item).Any(changed => changed) ||
                outputs.Zip(recipe.output, (after, before) => after.item != before.item).Any(changed => changed) ||
                producer != null && items[producer.GetID()] != producer ||
                requirement != null && techs.TryGetValue(requirement.GetID(), out var newTech) && newTech != requirement)
            {
                var clone = Object.Instantiate(recipe);
                owned.Add(clone);
                clone.name = recipe.name;
                clone.input = inputs;
                clone.output = outputs;
                if (producer != null)
                    clone.moduleProducingThisRecipe = items[producer.GetID()];
                if (requirement != null && techs.TryGetValue(requirement.GetID(), out var resolved))
                    clone.requiredTech = resolved;
                recipes[pair.Key] = clone;
            }
        }

        foreach (var entry in active.Entries.Where(entry => entry.Owner != "vanilla"))
        {
            try
            {
                switch (entry.Data)
                {
                    case ItemDefinition item when item.CraftingRecipe != null:
                        items[entry.Id].craftingRecipe = recipes[Id(entry, ContentKind.Recipe, item.CraftingRecipe)];
                        break;
                    case RecipeDefinition recipe:
                        FillRecipe(entry, recipe);
                        break;
                    case TechDefinition tech:
                        var asset = techs[entry.Id];
                        asset.Dependencies = tech.Prerequisites.Select(key => techs[Id(entry, ContentKind.Tech, key)]).ToArray();
                        if (tech.ResearchRecipe != null)
                            asset.Recipe = recipes[Id(entry, ContentKind.Recipe, tech.ResearchRecipe)];
                        break;
                }
            }
            catch (Exception exception)
            {
                throw new ContentLoadException(entry, exception);
            }
        }

        foreach (var entry in active.Entries.Where(entry => entry.Data is RecipeExtension))
        {
            var extension = (RecipeExtension)entry.Data;
            var id = Id(entry, ContentKind.Recipe, extension.Recipe);
            if (extension.AdditionalProducer != null)
                additionalProducers.Add((Id(entry, ContentKind.Item, extension.AdditionalProducer), id));
            if (extension.RequiresTech == null)
                continue;
            if (extendedRecipes.Add(id) && vanilla.Recipes.TryGetValue(id, out var original) && recipes[id] == original)
            {
                var clone = Object.Instantiate(original);
                owned.Add(clone);
                clone.name = original.name;
                recipes[id] = clone;
            }
            recipes[id].requiredTech = techs[Id(entry, ContentKind.Tech, extension.RequiresTech)];
        }
        foreach (var item in items.Values.Where(item => item.craftingRecipe != null))
        {
            var original = item.craftingRecipe;
            if (recipes.TryGetValue(original.GetID(), out var winner) && winner != original)
            {
                item.craftingRecipe = winner;
                restoreItemRecipes[item] = original;
            }
        }
    }

    private Ingredient Replace(Ingredient ingredient) =>
        new() { item = items[ingredient.item.GetID()], amount = ingredient.amount };

    private Item MakeItem(RegisteredContent entry, ItemDefinition definition, VanillaCatalog vanilla)
    {
        var asset = vanilla.Items.TryGetValue(entry.Id, out var template)
            ? Object.Instantiate(template)
            : ScriptableObject.CreateInstance<Item>();
        owned.Add(asset);
        AssetId(asset) = entry.Id;
        asset.name = definition.Identifier ?? template?.GetIdentifier() ?? entry.Address.Key;
        asset.ItemName = strings!.Text($"item:{entry.Id}:name", definition.Name);
        asset.ItemDescription = definition.Description is { } description
            ? strings.Text($"item:{entry.Id}:description", description) : new UnityEngine.Localization.LocalizedString();
        asset.FlavorText ??= new UnityEngine.Localization.LocalizedString();
        asset.ItemTexture = definition.Texture();
        if (definition.OwnsTexture)
            owned.Add(asset.ItemTexture);
        asset.itemCategory = definition.Category ?? template?.itemCategory ?? default;
        asset.itemSubCategory = definition.Subcategory ?? template?.itemSubCategory ?? default;
        asset.modulePrefabs ??= Array.Empty<GameObject>();
        return asset;
    }

    private Tech MakeTech(RegisteredContent entry, TechDefinition definition)
    {
        var tech = Allocate<Tech>(entry);
        tech.TechName = entry.Address.Key;
        tech.DisplayName = strings!.Text($"tech:{entry.Id}:name", definition.Name);
        tech.Description = definition.Description is { } description
            ? strings.Text($"tech:{entry.Id}:description", description) : new UnityEngine.Localization.LocalizedString();
        tech.Amount = definition.Amount;
        tech.ModulesToUnlock = Array.Empty<Item>();
        tech.RecipesToUnlock = Array.Empty<Recipe>();
        if (definition.Icon != null)
        {
            tech.Icon = definition.Icon();
            if (definition.OwnsIcon)
                owned.Add(tech.Icon);
        }
        return tech;
    }

    private T Allocate<T>(RegisteredContent entry) where T : IdAsset
    {
        var asset = ScriptableObject.CreateInstance<T>();
        owned.Add(asset);
        AssetId(asset) = entry.Id;
        asset.name = entry.Address.Key;
        return asset;
    }

    private int Id(RegisteredContent entry, ContentKind kind, string key) =>
        snapshot!.Find(kind, ContentKeys.Qualify(entry.Owner, key))!.Id;

    private void FillRecipe(RegisteredContent entry, RecipeDefinition definition)
    {
        var recipe = recipes[entry.Id];
        recipe.input = Ingredients(definition.Inputs);
        recipe.output = Ingredients(definition.Outputs);
        var display = recipe.output.FirstOrDefault()?.item ?? recipe.input.FirstOrDefault()?.item;
        recipe.RecipeName = definition.Name != null ? strings!.Text($"recipe:{entry.Id}:name", definition.Name)
            : display?.ItemName ?? new UnityEngine.Localization.LocalizedString();
        recipe.RecipeTexture = display?.ItemTexture;
        recipe.RecipeCategory = display?.itemCategory ?? default;
        recipe.recipeDuration = definition.Duration;
        if (definition.Producer != null)
            recipe.moduleProducingThisRecipe = items[Id(entry, ContentKind.Item, definition.Producer)];
        if (definition.Tech != null)
            recipe.requiredTech = techs[Id(entry, ContentKind.Tech, definition.Tech)];

        List<Ingredient> Ingredients(IEnumerable<IngredientDefinition> list) => list.Select(ingredient => new Ingredient
        {
            item = items[ResolveIngredient(snapshot!, entry.Owner, ingredient)!.Value],
            amount = ingredient.Amount
        }).ToList();
    }

    private void Publish(DataRegistryManager manager, TechTree tree)
    {
        var registry = manager.dataRegistry;
        var originalItems = registry.items.ToArray();
        var originalRecipes = registry.recipes.ToArray();
        var originalTechs = tree.allTech;
        var oldItems = ItemIndex(manager);
        var oldRecipes = RecipeIndex(manager);
        var oldNames = IdentifierIndex(manager);
        var oldBlocks = BlockIndex(manager);

        restoreManaged = () =>
        {
            if (registry != null)
            {
                registry.items.Clear();
                registry.items.AddRange(originalItems);
                registry.recipes.Clear();
                registry.recipes.AddRange(originalRecipes);
            }
            if (tree != null)
                tree.allTech = originalTechs;
            if (manager == null)
                return;
            ItemIndex(manager) = oldItems;
            RecipeIndex(manager) = oldRecipes;
            IdentifierIndex(manager) = oldNames;
            BlockIndex(manager) = oldBlocks;
        };

        registry.items.Clear();
        registry.items.AddRange(items.Values);
        registry.recipes.Clear();
        registry.recipes.AddRange(recipes.Values);
        ItemIndex(manager) = items;
        RecipeIndex(manager) = recipes;
        IdentifierIndex(manager) = items.Values.GroupBy(item => item.GetIdentifier(), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        BlockIndex(manager) = oldBlocks.ToDictionary(pair => pair.Key, pair => recipes[pair.Value.GetID()]);
        tree.allTech = originalTechs.Select(tech => tech != null ? techs[tech.GetID()] : tech)
            .Concat(techs.Values.Where(tech => !originalTechs.Any(original => original != null && original.GetID() == tech.GetID()))).ToArray();

        foreach (var tech in techs.Values)
        {
            var existingRecipes = tech.RecipesToUnlock ?? Array.Empty<Recipe>();
            var existingItems = tech.ModulesToUnlock ?? Array.Empty<Item>();
            var dependencies = tech.Dependencies ?? Array.Empty<Tech>();
            unlocks.Add(tech, (tech.RecipesToUnlock, tech.ModulesToUnlock, tech.Dependencies));
            var added = recipes.Values.Where(recipe => recipe.requiredTech == tech && (recipeDefinitions.ContainsKey(recipe.GetID()) || extendedRecipes.Contains(recipe.GetID()))).ToArray();
            tech.RecipesToUnlock = existingRecipes.Where(recipe => recipe != null)
                .Select(recipe => recipes.TryGetValue(recipe.GetID(), out var winner) ? winner : recipe)
                .Where(recipe => (!recipeDefinitions.ContainsKey(recipe.GetID()) && !extendedRecipes.Contains(recipe.GetID())) || recipe.requiredTech == tech)
                .Concat(added.Where(recipe => !IsOrganBuild(recipe))).Distinct().ToArray();
            tech.ModulesToUnlock = existingItems.Where(item => item != null)
                .Select(item => items.TryGetValue(item.GetID(), out var winner) ? winner : item)
                .Concat(added.Where(IsOrganBuild).Select(recipe => recipe.output[0].item)).Distinct().ToArray();
            tech.Dependencies = dependencies.Where(dependency => dependency != null)
                .Select(dependency => techs.TryGetValue(dependency.GetID(), out var winner) ? winner : dependency).ToArray();
        }
    }

    private bool IsOrganBuild(Recipe recipe) =>
        recipeDefinitions.TryGetValue(recipe.GetID(), out var definition) && definition.InBuildMenu &&
        recipe.output.Count > 0 && organTemplates.ContainsKey(recipe.output[0].item.GetID());

    internal void PopulateMenu(CraftingModuleRecipes menu)
    {
        if (!Applied || menus.ContainsKey(menu))
            return;
        var original = menu.availableRecipes.ToArray();
        menus.Add(menu, original);
        menu.availableRecipes.Clear();
        menu.availableRecipes.AddRange(original.Where(recipe => recipe != null)
            .Select(recipe => recipes.TryGetValue(recipe.GetID(), out var winner) ? winner : recipe)
            .Concat(recipeDefinitions.Where(pair => pair.Value.InBuildMenu).Select(pair => recipes[pair.Key]))
            .Distinct());
    }

    internal bool TryBuild(Recipe? recipe, BuildMenuUIController menu, TechTree tree, out bool result)
    {
        if (recipe != null && recipeDefinitions.TryGetValue(recipe.GetID(), out var definition) && definition.BuildAction != null)
        {
            result = definition.BuildAction(menu, tree);
            return true;
        }
        result = false;
        return false;
    }

    internal Recipe? ManagedTooltip(int id) =>
        recipes.TryGetValue(id, out var recipe) && recipe.output.Any(item => managedOnlyItems.Contains(item.item.GetID()))
            ? recipe : null;

    public void Dispose()
    {
        ecs?.Dispose();
        ecs = null;
        foreach (var pair in menus)
        {
            if (pair.Key == null)
                continue;
            pair.Key.availableRecipes.Clear();
            pair.Key.availableRecipes.AddRange(pair.Value);
        }
        menus.Clear();
        foreach (var pair in unlocks)
        {
            if (pair.Key == null)
                continue;
            pair.Key.RecipesToUnlock = pair.Value.Recipes!;
            pair.Key.ModulesToUnlock = pair.Value.Modules!;
            pair.Key.Dependencies = pair.Value.Dependencies!;
        }
        unlocks.Clear();
        foreach (var pair in restoreItemRecipes)
            if (pair.Key != null)
                pair.Key.craftingRecipe = pair.Value;
        restoreItemRecipes.Clear();
        restoreManaged?.Invoke();
        restoreManaged = null;
        strings?.Dispose();
        strings = null;
        foreach (var asset in owned)
            if (asset != null)
                Object.Destroy(asset);
        owned.Clear();
        recipeDefinitions.Clear();
        techDefinitions.Clear();
        organTemplates.Clear();
        additionalProducers.Clear();
        extendedRecipes.Clear();
        managedOnlyItems.Clear();
        items.Clear();
        recipes.Clear();
        techs.Clear();
        snapshot = null;
        Result = null;
    }
}

internal sealed class ContentLoadException : Exception
{
    internal ContentLoadException(RegisteredContent entry, Exception inner)
        : base($"{entry.Source ?? entry.Address.ToString()}: {inner.Message}", inner) => ModId = entry.Owner;

    internal string ModId { get; }
}
