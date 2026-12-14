using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Biofactory.Simulation;

namespace Biofactory.Modframework;

internal static class ContentValidator
{
    internal static RegistryResult Resolve(IEnumerable<RegisteredContent> vanilla, ModPlan plan, ItemToModuleSystem? modules)
    {
        return ContentRegistry.Resolve(vanilla, plan, validateGraph: snapshot => CheckGraph(snapshot, modules, false));
    }

    internal static IReadOnlyList<ModDiagnostic> Preview(ModPlan plan) =>
        ContentRegistry.Preview(plan, snapshot => CheckGraph(snapshot, null, true));

    private static string? CheckGraph(RegistrySnapshot snapshot, ItemToModuleSystem? modules, bool preview)
    {
        // A replacement can invalidate an earlier recipe, producer or prerequisite.
        var identifiers = new HashSet<string>(snapshot.Entries.Where(entry => entry.Data is Item)
            .Select(ItemIdentifier), StringComparer.Ordinal);
        foreach (var entry in snapshot.Entries.Where(entry => entry.Owner != "vanilla"))
        {
            if (entry.Data is ItemDefinition && !identifiers.Add(ItemIdentifier(entry)))
                return $"{entry.Address}: identifier '{ItemIdentifier(entry)}' belongs to another item ID.";
            if (Validate(snapshot, entry, modules, preview) is { } error)
                return $"{entry.Source ?? entry.Address.ToString()}: {error}";
        }
        return CheckProduction(snapshot) ?? CheckResearch(snapshot);
    }

    private static string? CheckProduction(RegistrySnapshot snapshot)
    {
        var managed = snapshot.Entries.Where(entry => entry.Data is ItemDefinition { ManagedOnly: true })
            .Select(entry => entry.Id).ToHashSet();
        var extended = new HashSet<int>();
        foreach (var entry in snapshot.Entries)
            if (entry.Data is RecipeExtension { AdditionalProducer: not null } extension &&
                snapshot.Find(ContentKind.Recipe, ContentKeys.Qualify(entry.Owner, extension.Recipe)) is { } target)
                extended.Add(target.Id);

        foreach (var entry in snapshot.Entries)
        {
            if (entry.Data is RecipeDefinition recipe && (recipe.Producer != null || extended.Contains(entry.Id)))
            {
                if (recipe.Outputs.Count != 1 || !(recipe.Duration > 0) || float.IsInfinity(recipe.Duration))
                    return $"{entry.Address} needs one output and a positive finite production duration.";
                if (recipe.Inputs.Concat(recipe.Outputs).Any(i => ResolveIngredient(snapshot, entry.Owner, i) is int id && managed.Contains(id)))
                    return $"{entry.Address} uses a managed-only item in production.";
            }
            if (managed.Count > 0 && entry.Data is Recipe vanilla &&
                (vanilla.input.Concat(vanilla.output).Any(i => managed.Contains(i.item.GetID())) ||
                 vanilla.moduleProducingThisRecipe != null && managed.Contains(vanilla.moduleProducingThisRecipe.GetID())))
                return $"{entry.Address} references a managed-only replacement in the native registry.";
        }
        return null;
    }

    private static string? CheckResearch(RegistrySnapshot snapshot)
    {
        var visited = new HashSet<int>();
        var visiting = new HashSet<int>();
        string? Visit(RegisteredContent entry)
        {
            if (visited.Contains(entry.Id))
                return null;
            if (!visiting.Add(entry.Id))
                return $"Research prerequisite cycle through '{entry.Address.Key}'.";
            IEnumerable<RegisteredContent?> dependencies = entry.Data switch
            {
                TechDefinition definition => definition.Prerequisites.Select(key =>
                    snapshot.Find(ContentKind.Tech, ContentKeys.Qualify(entry.Owner, key))),
                Tech tech => (tech.Dependencies ?? Array.Empty<Tech>()).Where(t => t != null)
                    .Select(t => snapshot.Find(ContentKind.Tech, t.GetID())),
                _ => Array.Empty<RegisteredContent>()
            };
            foreach (var dependency in dependencies)
                if (dependency != null && Visit(dependency) is { } error)
                    return error;
            visiting.Remove(entry.Id);
            visited.Add(entry.Id);
            return null;
        }

        foreach (var entry in snapshot.Entries.Where(entry => entry.Data is TechDefinition))
            if (Visit(entry) is { } error)
                return error;
        return null;
    }

    private static string? Validate(RegistrySnapshot active, RegisteredContent entry, ItemToModuleSystem? modules, bool preview)
    {
        RegisteredContent? Reference(ContentKind kind, string key) => active.Find(kind, ContentKeys.Qualify(entry.Owner, key));
        bool Deferred(string key) => preview && key.StartsWith("vanilla:", StringComparison.Ordinal);
        bool Missing(ContentKind kind, string key) => Reference(kind, key) == null && !Deferred(key);
        bool CraftingProducer(string key)
        {
            var producer = Reference(ContentKind.Item, key);
            if (producer == null)
                return Deferred(key);
            if (producer.Data is ItemDefinition { OrganTemplate: { } templateKey })
            {
                producer = active.Find(ContentKind.Item, ContentKeys.Qualify(producer.Owner, templateKey));
                if (producer == null)
                    return Deferred(templateKey);
            }
            if (producer.Data is ItemDefinition { ManagedOnly: true })
                return false;
            if (modules == null)
                return true;
            var world = modules.World;
            var prefabs = ItemToModuleSystem.GetModulesFromItem(producer.Id);
            return prefabs != null && prefabs.Count > 0 && prefabs.Where(prefab => prefab != Unity.Entities.Entity.Null)
                .Any() && prefabs.Where(prefab => prefab != Unity.Entities.Entity.Null)
                .All(prefab => world.EntityManager.HasComponent<CraftingComponent>(prefab) &&
                    world.EntityManager.HasBuffer<OutputSlot>(prefab));
        }
        switch (entry.Data)
        {
            case ItemDefinition item:
                if (item.OrganTemplate is { } template)
                {
                    var target = Reference(ContentKind.Item, template);
                    if (item.ManagedOnly || (target == null ? !Deferred(template) : target.Data is not Item ||
                        modules != null && ItemToModuleSystem.GetModulesFromItem(target.Id) is not { Count: > 0 }))
                        return $"template '{template}' needs existing vanilla module prefabs and an ECS item.";
                }
                var identifier = item.Identifier ?? entry.Address.Key;
                if (Encoding.UTF8.GetByteCount(identifier) > 61 || identifier.Length == 0)
                    return "identifier must contain between 1 and 61 UTF-8 bytes.";
                if (item.CraftingRecipe != null && Missing(ContentKind.Recipe, item.CraftingRecipe))
                    return $"crafting recipe '{item.CraftingRecipe}' is unavailable.";
                return null;
            case RecipeDefinition recipe:
                if (recipe.Outputs.Count == 0 && (recipe.Producer != null || recipe.InBuildMenu))
                    return "a production or build recipe needs an output.";
                if (recipe.Tech != null && Missing(ContentKind.Tech, recipe.Tech))
                    return $"requiresTech '{recipe.Tech}' is unavailable.";
                foreach (var ingredient in recipe.Inputs.Concat(recipe.Outputs))
                {
                    if (ingredient.Amount <= 0 || ResolveIngredient(active, entry.Owner, ingredient) == null &&
                        !(preview && ingredient.TemplateRecipeId.HasValue || Deferred(ingredient.Item)))
                        return $"ingredient '{ingredient.Item}' must resolve to an item with a positive amount.";
                }
                if (recipe.Producer == null)
                    return null;
                if (!CraftingProducer(recipe.Producer))
                    return $"producer '{recipe.Producer}' must have crafting prefabs with output slots.";
                return null;
            case RecipeExtension extension:
                if (Missing(ContentKind.Recipe, extension.Recipe))
                    return $"recipe '{extension.Recipe}' is unavailable.";
                if (extension.RequiresTech == null && extension.AdditionalProducer == null)
                    return "specify a tech or producer to extend this recipe.";
                if (extension.RequiresTech != null && Missing(ContentKind.Tech, extension.RequiresTech))
                    return $"tech '{extension.RequiresTech}' is unavailable.";
                if (extension.AdditionalProducer != null && !CraftingProducer(extension.AdditionalProducer))
                    return $"producer '{extension.AdditionalProducer}' must have crafting prefabs with output slots.";
                return null;
            case TechDefinition tech:
                if (tech.Amount <= 0 || tech.Prerequisites.Any(key => Missing(ContentKind.Tech, key)))
                    return "tech needs a positive amount and resolvable prerequisites.";
                if (tech.ResearchRecipe != null && Missing(ContentKind.Recipe, tech.ResearchRecipe))
                    return $"research recipe '{tech.ResearchRecipe}' is unavailable.";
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

    internal static int? ResolveIngredient(RegistrySnapshot active, string owner, IngredientDefinition ingredient)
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

}
