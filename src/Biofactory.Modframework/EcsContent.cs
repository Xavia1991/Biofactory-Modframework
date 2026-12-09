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
        foreach (var group in definitions.Keys.Select(id => recipes[id]).Where(recipe => recipe.moduleProducingThisRecipe != null)
            .Select(recipe => (Producer: recipe.moduleProducingThisRecipe.GetID(), Recipe: recipe.GetID()))
            .Concat(additionalProducers).GroupBy(pair => pair.Producer))
            AddCraftingRecipes(group.Key, group.Select(pair => pair.Recipe));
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

    private void AddCraftingRecipes(int producer, IEnumerable<int> additions)
    {
        var added = additions.ToArray();
        foreach (var prefab in ItemToModuleSystem.GetModulesFromItem(producer))
        {
            if (prefab == Entity.Null)
                continue;
            var component = Manager.GetComponentData<CraftingComponent>(prefab);
            var ids = new HashSet<int>();
            var ordered = new List<int>();
            if (component.AvailableRecipes.IsCreated)
            {
                ref var source = ref component.AvailableRecipes.Value.RecipeIDs;
                for (var index = 0; index < source.Length; index++)
                    if (ids.Add(source[index]))
                        ordered.Add(source[index]);
            }
            foreach (var id in added)
                if (ids.Add(id))
                    ordered.Add(id);

            originalCrafting.Add(prefab, component);
            var builder = new BlobBuilder(Allocator.Temp);
            try
            {
                ref var root = ref builder.ConstructRoot<RecipeBlobAsset>();
                var array = builder.Allocate(ref root.RecipeIDs, ordered.Count);
                for (var index = 0; index < ordered.Count; index++)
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
