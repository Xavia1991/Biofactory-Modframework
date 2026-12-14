using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using Biofactory.Modframework;
using Biofactory.Simulation;
using Unity.Entities;
using UnityEngine;

// Test copy only. Start a test map and reload it once. Never install in a player's game.
[BepInPlugin("test.worldregression", "World regression", "1.0")]
[BepInDependency(ModFramework.PluginId)]
public sealed class WorldRegression : BaseUnityPlugin
{
    private int ready, closed, recipeId;
    private bool live;
    private bool titleChecked;

    private static void Register(string id, Action<ModRegistration> configure, params string[] dependencies) =>
        ModFramework.RegisterMod(new ModManifest("test." + id, id, new Version(1, 0), dependencies), configure);

    private static OrganDefinition Variant(string name) =>
        new(name, () => Texture2D.whiteTexture, "vanilla:compactor");

    private void Awake()
    {
        Register("original", mod => mod.RegisterOrgan("one", Variant("Original")));
        Register("winner", mod =>
        {
            var replacement = Variant("Replacement");
            replacement.ReplacesItem = replacement.ReplacesRecipe = "test.original:one";
            mod.RegisterOrgan("two", replacement);
            mod.RegisterOrgan("extra", Variant("Extra"));
        }, "test.original");
        Register("cycle", mod =>
        {
            mod.RegisterTech("one", new TechDefinition("One") { Prerequisites = new[] { "two" } });
            mod.RegisterTech("two", new TechDefinition("Two") { Prerequisites = new[] { "one" } });
        });
        Register("managed", mod =>
        {
            mod.RegisterItem("ui", new ItemDefinition("UI", () => Texture2D.whiteTexture) { ManagedOnly = true });
            mod.RegisterRecipe("invalid", new RecipeDefinition
            {
                Producer = "vanilla:compactor", Duration = 1, Outputs = new[] { new IngredientDefinition("ui", 1) }
            });
        });
        Register("failed", mod => mod.RegisterBehavior(ActivationMode.World, enabled =>
        {
            if (enabled)
                throw new InvalidOperationException("Expected activation failure");
        }));
        Register("dependent", mod => { }, "test.failed");
        ModFramework.WorldClosing += () => closed++;
        ModFramework.WorldReady += Check;
    }

    private static IReadOnlyDictionary<string, string> Issues()
    {
        var framework = Chainloader.PluginInfos[ModFramework.PluginId].Instance;
        return (IReadOnlyDictionary<string, string>)framework.GetType()
            .GetMethod("AvailabilityIssues", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(framework, null)!;
    }

    private void Update()
    {
        if (titleChecked || ready > 0 || !Resources.FindObjectsOfTypeAll<MainMenuUIController>().Any(menu => menu.isActiveAndEnabled))
            return;
        titleChecked = true;
        var issues = Issues();
        if (!issues.ContainsKey("test.cycle") || !issues.ContainsKey("test.managed") ||
            issues.ContainsKey("test.winner") || issues.ContainsKey("biofactory.nervennetz"))
            throw new Exception($"Title preflight mismatch: {string.Join(", ", issues.Keys)}");
        Logger.LogInfo("PASS title preflight");
    }

    private void Check(World world)
    {
        ready++;
        var issues = Issues();
        if (!issues["test.cycle"].Contains("cycle") || !issues["test.managed"].Contains("managed-only") ||
            !issues.ContainsKey("test.failed") || !issues.ContainsKey("test.dependent"))
            throw new Exception("Unavailable mods missing from preflight");
        var first = ModFramework.FindItem("test.original:one")!;
        if (first == null || first != ModFramework.FindItem("test.winner:two") ||
            first.craftingRecipe != ModFramework.FindRecipe("test.original:one"))
            throw new Exception("Organ aliases disagree");
        var map = world.GetExistingSystemManaged<ItemToModuleSystem>().ItemToPrefabMap;
        CraftingComponent Craft(string key) =>
            world.EntityManager.GetComponentData<CraftingComponent>(map[ModFramework.FindItem(key)!.GetID()][0]);
        var old = Craft("vanilla:compactor");
        if (ready == 1)
        {
            // Obtain a real recipe ID from this build instead of assuming a fixed vanilla ID.
            recipeId = old.AvailableRecipes.Value.RecipeIDs[0];
            Register("move", mod =>
            {
                mod.RegisterRecipe("new", new RecipeDefinition
                {
                    Producer = "test.original:one", Duration = 1,
                    Inputs = new[] { new IngredientDefinition("vanilla:algae", 2) },
                    Outputs = new[] { new IngredientDefinition("vanilla:algae", 1) }
                }).Replaces = $"vanilla:id.{recipeId}";
                mod.ExtendRecipe("extend", new RecipeExtension("new") { AdditionalProducer = "test.winner:extra" });
            }, "test.winner");
            Register("live", mod => mod.RegisterBehavior(ActivationMode.Live, enabled => live = enabled), "test.move");
            Logger.LogInfo($"PASS first world, organ replacement and availability. Moving {recipeId} on reload.");
            return;
        }
        if (closed != ready - 1 || !live || old.IsRecipeAvailable(recipeId) ||
            !Craft("test.winner:two").IsRecipeAvailable(recipeId) || !Craft("test.winner:extra").IsRecipeAvailable(recipeId))
            throw new Exception($"Producer, live activation or lifecycle mismatch (ready={ready}, closed={closed}, live={live})");
        Logger.LogInfo("PASS world regression including moved recipe and explicit producer");
    }
}
