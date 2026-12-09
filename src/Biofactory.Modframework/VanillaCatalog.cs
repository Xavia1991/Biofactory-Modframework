using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Biofactory.Simulation;

namespace Biofactory.Modframework;

internal sealed class VanillaCatalog
{
    internal VanillaCatalog(DataRegistryManager manager, TechTree tree)
    {
        Items = manager.dataRegistry.items.Where(item => item != null).GroupBy(item => item.GetID())
            .ToDictionary(group => group.Key, group => manager.GetItem(group.Key));
        Recipes = manager.dataRegistry.recipes.Where(recipe => recipe != null).GroupBy(recipe => recipe.GetID())
            .ToDictionary(group => group.Key, group => manager.GetRecipe(group.Key));
        Techs = tree.allTech.Where(tech => tech != null).GroupBy(tech => tech.GetID())
            .ToDictionary(group => group.Key, group => group.First());
    }

    internal Dictionary<int, Item> Items { get; }
    internal Dictionary<int, Recipe> Recipes { get; }
    internal Dictionary<int, Tech> Techs { get; }

    internal IEnumerable<RegisteredContent> Entries()
    {
        var raw = Items.Select(pair => (Kind: ContentKind.Item, Id: pair.Key, Name: pair.Value.GetIdentifier(), Data: (object)pair.Value))
            .Concat(Recipes.Select(pair => (Kind: ContentKind.Recipe, Id: pair.Key, Name: pair.Value.name, Data: (object)pair.Value)))
            .Concat(Techs.Select(pair => (Kind: ContentKind.Tech, Id: pair.Key, Name: pair.Value.TechName, Data: (object)pair.Value)));
        foreach (var group in raw.GroupBy(entry => (entry.Kind, Key: Slug(entry.Name))))
        {
            var unique = group.Count() == 1;
            foreach (var entry in group)
            {
                var numericKey = $"vanilla:id.{entry.Id.ToString(CultureInfo.InvariantCulture)}";
                yield return new RegisteredContent(new ContentAddress(entry.Kind, numericKey), entry.Id, entry.Data);
                if (unique && group.Key.Key is { } key && !key.StartsWith("id.", StringComparison.Ordinal))
                    yield return new RegisteredContent(new ContentAddress(entry.Kind, $"vanilla:{key}"), entry.Id, entry.Data);
            }
        }
    }

    private static string? Slug(string? name)
    {
        if (name == null)
            return null;
        var slug = new StringBuilder();
        var previousLowercase = false;
        foreach (var character in name)
        {
            var letter = char.ToLowerInvariant(character);
            if (letter >= 'a' && letter <= 'z' || letter >= '0' && letter <= '9')
            {
                if (char.IsUpper(character) && previousLowercase)
                    slug.Append('-');
                slug.Append(letter);
            }
            else if (slug.Length > 0 && slug[slug.Length - 1] != '-')
                slug.Append('-');
            previousLowercase = char.IsLower(character);
        }
        var result = slug.ToString().Trim('-');
        return result.Length == 0 ? null : result;
    }
}
