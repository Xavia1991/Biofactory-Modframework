using System;
using System.Collections.Generic;
using System.Linq;
using Biofactory.Simulation;
using Unity.Collections;
using Unity.Entities;

namespace Biofactory.Modframework;

internal sealed class EcsContent : IDisposable
{
    private readonly ItemToModuleSystem modules;
    private readonly World world;
    private readonly IReadOnlyDictionary<int, Item> items;
    private readonly IReadOnlyDictionary<int, Recipe> recipes;
    private readonly IReadOnlyDictionary<int, RecipeDefinition> definitions;
    private readonly IReadOnlyDictionary<int, int> templates;
    private readonly IReadOnlyList<(int Producer, int Recipe)> additionalProducers;
    private readonly ISet<int> managedOnlyItems;
    private readonly List<Entity> clonedPrefabs = new();
    private readonly Dictionary<int, List<Entity>?> originalPrefabMaps = new();
    private readonly Dictionary<Entity, CraftingComponent> originalCrafting = new();
    private readonly List<BlobAssetReference<RecipeBlobAsset>> craftingBlobs = new();
    private Entity registryEntity;
    private DataRegistrySingletonComponent originalRegistry;
    private BlobAssetReference<DataRegistryBlob> registryBlob;

    internal EcsContent(ItemToModuleSystem modules, IReadOnlyDictionary<int, Item> items,
        IReadOnlyDictionary<int, Recipe> recipes, IReadOnlyDictionary<int, RecipeDefinition> definitions,
        IReadOnlyList<(int Producer, int Recipe)> additionalProducers, IReadOnlyDictionary<int, int> templates, ISet<int> managedOnlyItems)
    {
        this.modules = modules;
        world = modules.World;
        this.items = items;
        this.recipes = recipes;
        this.definitions = definitions;
        this.templates = templates;
        this.additionalProducers = additionalProducers;
        this.managedOnlyItems = managedOnlyItems;
    }

    private EntityManager Manager => world.EntityManager;

    internal void Apply()
    {
        Manager.CompleteAllTrackedJobs();
        using var query = Manager.CreateEntityQuery(ComponentType.ReadWrite<DataRegistrySingletonComponent>());
        registryEntity = query.GetSingletonEntity();
        originalRegistry = Manager.GetComponentData<DataRegistrySingletonComponent>(registryEntity);
        registryBlob = BuildRegistry();
        Manager.SetComponentData(registryEntity, new DataRegistrySingletonComponent { dataRegistry = registryBlob });

        foreach (var template in templates)
            ClonePrefabs(template.Key, template.Value);
        var assignments = definitions.Keys.Select(id => recipes[id]).Where(recipe => recipe.moduleProducingThisRecipe != null)
            .Select(recipe => (Producer: recipe.moduleProducingThisRecipe.GetID(), Recipe: recipe.GetID()))
            .Concat(additionalProducers).ToLookup(pair => pair.Producer, pair => pair.Recipe);
        if (definitions.Count == 0 && assignments.Count == 0)
            return;

        // The old producer may have no additions. Visit its prefab too, including shared variants.
        var wanted = new Dictionary<Entity, List<int>>();
        foreach (var pair in modules.ItemToPrefabMap)
        {
            foreach (var prefab in pair.Value)
            {
                if (prefab == Entity.Null || !Manager.HasComponent<CraftingComponent>(prefab))
                    continue;
                if (!wanted.TryGetValue(prefab, out var ids))
                    wanted.Add(prefab, ids = new List<int>());
                ids.AddRange(assignments[pair.Key]);
            }
        }
        foreach (var pair in wanted)
            ReconcileRecipes(pair.Key, pair.Value);
    }

    private BlobAssetReference<DataRegistryBlob> BuildRegistry()
    {
        var builder = new BlobBuilder(Allocator.Temp);
        try
        {
            ref var root = ref builder.ConstructRoot<DataRegistryBlob>();
            var worldItems = items.Values.Where(item => !managedOnlyItems.Contains(item.GetID())).ToArray();
            var worldRecipes = recipes.Values.Where(recipe => !recipe.input.Concat(recipe.output)
                .Any(ingredient => managedOnlyItems.Contains(ingredient.item.GetID()))).ToArray();

            var itemArray = builder.Allocate(ref root.items, worldItems.Length);
            var itemIndex = builder.AllocateHashMap(ref root.itemsById, worldItems.Length);
            for (var index = 0; index < worldItems.Length; index++)
            {
                var item = worldItems[index];
                itemArray[index] = new ItemData(item);
                itemIndex.TryAdd(item.GetID(), index);
            }

            var recipeArray = builder.Allocate(ref root.recipes, worldRecipes.Length);
            var recipeIndex = builder.AllocateHashMap(ref root.recipesById, worldRecipes.Length);
            for (var index = 0; index < worldRecipes.Length; index++)
            {
                var recipe = worldRecipes[index];
                ref var data = ref recipeArray[index];
                data = new RecipeData(recipe);
                FillIngredients(ref builder, ref data.inputIngredients, recipe.input);
                FillIngredients(ref builder, ref data.outputIngredients, recipe.output);
                recipeIndex.TryAdd(recipe.GetID(), index);
            }

            ref var vanilla = ref originalRegistry.dataRegistry.Value;
            var sheets = builder.Allocate(ref root.spriteSheets, vanilla.spriteSheets.Length);
            var sheetIndex = builder.AllocateHashMap(ref root.spriteSheetsById, vanilla.spriteSheets.Length);
            for (var index = 0; index < vanilla.spriteSheets.Length; index++)
            {
                ref var source = ref vanilla.spriteSheets[index];
                ref var destination = ref sheets[index];
                destination.spriteSheetID = source.spriteSheetID;
                destination.textureSize = source.textureSize;
                destination.moduleSize = source.moduleSize;
                destination.moduleOffset = source.moduleOffset;
                var animations = builder.Allocate(ref destination.animations, source.animations.Length);
                for (var animationIndex = 0; animationIndex < animations.Length; animationIndex++)
                {
                    ref var oldFrames = ref source.animations[animationIndex].frames;
                    var frames = builder.Allocate(ref animations[animationIndex].frames, oldFrames.Length);
                    for (var frameIndex = 0; frameIndex < frames.Length; frameIndex++)
                        frames[frameIndex] = oldFrames[frameIndex];
                }
                sheetIndex.TryAdd(source.spriteSheetID, index);
            }

            return builder.CreateBlobAssetReference<DataRegistryBlob>(Allocator.Persistent);
        }
        finally
        {
            builder.Dispose();
        }
    }

    private static void FillIngredients(ref BlobBuilder builder, ref BlobArray<IngredientData> data, List<Ingredient> ingredients)
    {
        var array = builder.Allocate(ref data, ingredients.Count);
        for (var index = 0; index < ingredients.Count; index++)
            array[index] = new IngredientData(ingredients[index]);
    }

    private void ClonePrefabs(int itemId, int templateId)
    {
        var source = ItemToModuleSystem.GetModulesFromItem(templateId).ToArray();
        var variants = new List<Entity>(source.Length);
        foreach (var prefab in source)
        {
            if (prefab == Entity.Null)
            {
                variants.Add(Entity.Null);
                continue;
            }

            var clone = Manager.Instantiate(prefab);
            clonedPrefabs.Add(clone);
            if (Manager.HasBuffer<LinkedEntityGroup>(clone))
            {
                using var members = Manager.GetBuffer<LinkedEntityGroup>(clone).ToNativeArray(Allocator.Temp);
                foreach (var member in members)
                    MarkAsPrefab(member.Value);
            }
            MarkAsPrefab(clone);

            var data = Manager.GetComponentData<ModuleComponent>(clone);
            data.ItemID = itemId;
            Manager.SetComponentData(clone, data);
            variants.Add(clone);
        }
        var map = modules.ItemToPrefabMap;
        originalPrefabMaps.Add(itemId, map.TryGetValue(itemId, out var previous) ? previous : null);
        map[itemId] = variants;
    }

    private void MarkAsPrefab(Entity entity)
    {
        if (!Manager.HasComponent<Prefab>(entity))
            Manager.AddComponent<Prefab>(entity);
    }

    private void ReconcileRecipes(Entity prefab, List<int> additions)
    {
        var component = Manager.GetComponentData<CraftingComponent>(prefab);
        var original = new List<int>();
        if (component.AvailableRecipes.IsCreated)
        {
            ref var source = ref component.AvailableRecipes.Value.RecipeIDs;
            for (var index = 0; index < source.Length; index++)
                original.Add(source[index]);
        }
        if (additions.Count == 0 && !original.Any(definitions.ContainsKey))
            return;
        var ordered = original.Where(id => !definitions.ContainsKey(id) || additions.Contains(id))
            .Concat(additions).Distinct().ToArray();
        if (original.SequenceEqual(ordered))
            return;

        originalCrafting.Add(prefab, component);
        var builder = new BlobBuilder(Allocator.Temp);
        try
        {
            ref var root = ref builder.ConstructRoot<RecipeBlobAsset>();
            var array = builder.Allocate(ref root.RecipeIDs, ordered.Length);
            for (var index = 0; index < ordered.Length; index++)
                array[index] = ordered[index];
            component.AvailableRecipes = builder.CreateBlobAssetReference<RecipeBlobAsset>(Allocator.Persistent);
            craftingBlobs.Add(component.AvailableRecipes);
            Manager.SetComponentData(prefab, component);
        }
        finally
        {
            builder.Dispose();
        }
    }

    public void Dispose()
    {
        if (world.IsCreated)
        {
            Manager.CompleteAllTrackedJobs();
            if (registryBlob.IsCreated && Manager.Exists(registryEntity) &&
                Manager.GetComponentData<DataRegistrySingletonComponent>(registryEntity).dataRegistry.Equals(registryBlob))
                Manager.SetComponentData(registryEntity, originalRegistry);
            foreach (var pair in originalCrafting)
                if (Manager.Exists(pair.Key))
                    Manager.SetComponentData(pair.Key, pair.Value);
            foreach (var pair in originalPrefabMaps)
            {
                if (pair.Value != null && pair.Value.Any(Manager.Exists))
                    modules.ItemToPrefabMap[pair.Key] = pair.Value;
                else
                    modules.ItemToPrefabMap.Remove(pair.Key);
            }
            foreach (var prefab in clonedPrefabs)
                if (Manager.Exists(prefab))
                    Manager.DestroyEntity(prefab);
        }

        foreach (var blob in craftingBlobs)
            blob.Dispose();
        if (registryBlob.IsCreated)
            registryBlob.Dispose();
    }
}
