using System;
using System.Collections.Generic;
using System.Linq;
using Biofactory.Simulation;

namespace Biofactory.Modframework;

internal sealed class ModCatalog
{
    internal List<ModRegistration> Mods { get; } = new();
    internal HashSet<string> Disabled { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> Failed { get; } = new(StringComparer.Ordinal);

    internal ModPlan Plan(ISet<string> excluded) =>
        ContentRegistry.Plan(Mods.Select(mod => mod.Content), excluded, FrameworkPlugin.FrameworkVersion);

    internal HashSet<string> Exclusions() => new(Disabled.Concat(Failed), StringComparer.Ordinal);

    internal IReadOnlyDictionary<string, string> AvailabilityIssues(GameContent game, ItemToModuleSystem? modules)
    {
        var plan = Plan(Exclusions());
        var issues = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in Failed)
            issues[id] = "Activation failed";
        foreach (var id in Disabled)
            issues[id] = "Disabled";

        // Use the original catalog when called from the pause menu. Never treat a missing
        // title-screen catalog as an empty game with no valid vanilla references.
        IEnumerable<ModDiagnostic> errors;
        if (game.Applied)
            errors = ContentValidator.Resolve(game.Catalog, plan, modules).Diagnostics;
        else if (Services.TryGet<DataRegistryManager>(out var manager) && manager?.dataRegistry != null &&
            Services.TryGet<TechTree>(out var tree) && tree?.allTech != null)
            errors = ContentValidator.Resolve(new VanillaCatalog(manager, tree).Entries(), plan, null).Diagnostics;
        else
            errors = ContentValidator.Preview(plan);

        foreach (var error in errors.Where(d => d.Severity == DiagnosticSeverity.Error))
            issues[error.ModId] = error.Message;
        return issues;
    }
}
