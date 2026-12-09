using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Biofactory.Simulation;
using HarmonyLib;
using Unity.Mathematics;
using UnityEngine.UIElements;

namespace Biofactory.Modframework;

[HarmonyPatch(typeof(SaveAndLoadSystem), "BeginLoad")]
internal static class BeginWorldPatch
{
    private static void Prefix(SaveAndLoadSystem __instance) => FrameworkPlugin.Instance.BeginWorld(__instance.World);
}

[HarmonyPatch]
internal static class BuildMenuPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(BuildMenuUIController), "Build");
        yield return AccessTools.Method(typeof(BuildMenuUIController), nameof(BuildMenuUIController.GetMenuRecipeIDs));
    }

    private static void Prefix(CraftingModuleRecipes ___recipes)
    {
        if (___recipes != null)
            FrameworkPlugin.Instance.Game.PopulateMenu(___recipes);
    }
}

[HarmonyPatch(typeof(BuildMenuUIController), "StartBuilding", new[] { typeof(int?), typeof(quaternion?), typeof(int2?) })]
internal static class BuildActionPatch
{
    private static bool Prefix(BuildMenuUIController __instance, Recipe ___currentRecipe, TechTree ____techTree, ref bool __result)
    {
        if (___currentRecipe == null || !FrameworkPlugin.Instance.Game.TryBuild(___currentRecipe, __instance, ____techTree, out var result))
            return true;
        __result = result;
        return false;
    }
}

[HarmonyPatch(typeof(RecipeTooltipManipulator), "PopulateTooltip")]
internal static class ManagedRecipeTooltipPatch
{
    private static bool Prefix(int ___recipeID, VisualElement tooltip)
    {
        if (FrameworkPlugin.Instance.Game.ManagedTooltip(___recipeID) is not { } recipe)
            return true;
        new ManagedRecipeTooltip().Fill(recipe, tooltip);
        return false;
    }

    private sealed class ManagedRecipeTooltip : ModuleTooltipManipulator
    {
        internal void Fill(Recipe recipe, VisualElement tooltip)
        {
            SetRecipe(recipe);
            PopulateTooltip(tooltip);
        }
    }
}

[HarmonyPatch(typeof(TechViewUIController), "OnEnable")]
internal static class TechNodePatch
{
    private static void Prefix(TechViewUIController __instance)
    {
        var game = FrameworkPlugin.Instance.Game;
        if (!game.Applied || __instance.GetComponent<UIDocument>()?.rootVisualElement.Q("tree-content") is not { } tree)
            return;

        foreach (var original in tree.Children().ToArray())
        {
            if (original.ClassListContains("modframework-tech"))
            {
                original.RemoveFromHierarchy();
                continue;
            }
            if (original.dataSource is Tech source && game.FindTech(source.GetID()) is { } active)
                original.dataSource = active;
        }

        var present = tree.Children().Select(element => (element.dataSource as Tech)?.GetID()).ToHashSet();
        var maxX = tree.Children().Where(element => element.dataSource is Tech).Select(element => element.resolvedStyle.left)
            .Where(value => !float.IsNaN(value)).DefaultIfEmpty(0f).Max();
        var index = 0;
        foreach (var pair in game.NewTechs)
        {
            if (present.Contains(pair.Key) || game.FindTech(pair.Key) is not { } tech)
                continue;
            var node = new VisualElement { dataSource = tech };
            node.AddToClassList("tech-card");
            node.AddToClassList("modframework-tech");
            node.style.position = Position.Absolute;
            node.style.width = 224;
            node.style.minHeight = 120;
            node.style.left = pair.Value.UiX ?? maxX + 260 + index % 3 * 250;
            node.style.top = pair.Value.UiY ?? 100 + index / 3 * 160;
            var select = new Button();
            select.style.flexGrow = 1;
            var title = new Label { name = "title", text = tech.GetDisplayName() };
            void UpdateTitle(string value) => title.text = value;
            title.RegisterCallback<AttachToPanelEvent>(_ => tech.DisplayName.StringChanged += UpdateTitle);
            title.RegisterCallback<DetachFromPanelEvent>(_ => tech.DisplayName.StringChanged -= UpdateTitle);
            select.Add(title);
            node.Add(select);
            node.Add(new VisualElement { name = "icon" });
            node.Add(new Label { name = "demo-lock" });
            node.Add(new VisualElement { name = "unlock-container" });
            node.Add(new VisualElement { name = "cost-container" });
            node.Add(new VisualElement { name = "amount-text" });
            var progress = new VisualElement { name = "progress-slider-container" };
            progress.Add(new VisualElement { name = "progress-slider" });
            node.Add(progress);
            tree.Add(node);
            index++;
        }
    }
}
