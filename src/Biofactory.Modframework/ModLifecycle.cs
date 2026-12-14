using System;
using System.Collections.Generic;
using System.Linq;
using Biofactory.Simulation;

namespace Biofactory.Modframework;

internal sealed class ModLifecycle
{
    private readonly ModCatalog catalog;
    private readonly GameContent game;
    private readonly Action<ModDiagnostic> report;
    private readonly List<ModRegistration> activeBehavior = new();
    private readonly List<(ModRegistration Mod, string Name, Action<bool> Activate)> activeOptionalBehavior = new();
    private readonly List<ModRegistration> liveBehavior = new();

    internal ModLifecycle(ModCatalog catalog, GameContent game, Action<ModDiagnostic> report)
    {
        this.catalog = catalog;
        this.game = game;
        this.report = report;
    }

    internal bool IsActive(ModRegistration mod) => mod.LiveOnly
        ? liveBehavior.Contains(mod)
        : game.Result?.ActiveModIds.Contains(mod.Manifest.Id) == true;

    internal void RefreshLiveBehavior()
    {
        var excluded = catalog.Exclusions();
        var available = new HashSet<string>(StringComparer.Ordinal);
        if (game.Result is { } result)
        {
            // World changes are deferred. Keep live prerequisites pinned for active world mods.
            foreach (var mod in catalog.Mods.Where(mod => !mod.LiveOnly))
            {
                if (result.ActiveModIds.Contains(mod.Manifest.Id))
                {
                    available.Add(mod.Manifest.Id);
                    excluded.Remove(mod.Manifest.Id);
                }
                else
                    excluded.Add(mod.Manifest.Id);
            }
            var pinned = new HashSet<string>(available, StringComparer.Ordinal);
            foreach (var id in result.ActiveModIds.Reverse())
                if (pinned.Contains(id))
                    pinned.UnionWith(catalog.Mods.Single(mod => mod.Manifest.Id == id).Manifest.Dependencies);
            excluded.ExceptWith(pinned);
        }
        var desired = new List<ModRegistration>();
        foreach (var entry in catalog.Plan(excluded).Ordered)
        {
            var mod = catalog.Mods.Single(candidate => candidate.Manifest == entry.Manifest);
            if (!mod.LiveOnly || !mod.Manifest.Dependencies.All(available.Contains))
                continue;
            desired.Add(mod);
            available.Add(mod.Manifest.Id);
        }
        foreach (var mod in liveBehavior.Except(desired).Reverse().ToArray())
        {
            ChangeBehavior(mod, mod.ActivateLiveBehavior!, false);
            liveBehavior.Remove(mod);
            activeBehavior.Remove(mod);
        }
        available.ExceptWith(desired.Select(mod => mod.Manifest.Id));
        foreach (var mod in desired)
            if (mod.Manifest.Dependencies.All(available.Contains) && ActivateLive(mod))
                available.Add(mod.Manifest.Id);
    }

    private bool ActivateLive(ModRegistration mod)
    {
        if (liveBehavior.Contains(mod))
            return true;
        if (!ChangeBehavior(mod, mod.ActivateLiveBehavior!, true))
        {
            catalog.Failed.Add(mod.Manifest.Id);
            return false;
        }
        catalog.Failed.Remove(mod.Manifest.Id);
        liveBehavior.Add(mod);
        // A live feature depending on world content must stop before its provider.
        if (mod.Manifest.Dependencies.Any(id => catalog.Mods.Any(provider => provider.Manifest.Id == id &&
            (!provider.LiveOnly || activeBehavior.Contains(provider)))))
            activeBehavior.Add(mod);
        return true;
    }

    private bool ActivateRequired(ModRegistration mod) => mod.LiveOnly
        ? ActivateLive(mod)
        : mod.ActivateWorldBehavior == null || ChangeBehavior(mod, mod.ActivateWorldBehavior, true);

    internal void ApplyWorld(DataRegistryManager manager, TechTree tree, ItemToModuleSystem moduleSystem)
    {
        catalog.Failed.Clear();
        var excluded = new HashSet<string>(catalog.Disabled, StringComparer.Ordinal);
        try
        {
            var definitions = catalog.Mods.Select(mod => mod.Content).ToArray();
            while (true)
            {
                game.Apply(manager, tree, moduleSystem, definitions, excluded, FrameworkPlugin.FrameworkVersion, report);
                catalog.Failed.UnionWith(excluded.Except(catalog.Disabled));
                var failed = false;
                foreach (var id in game.Result!.ActiveModIds)
                {
                    var mod = catalog.Mods.Single(entry => entry.Manifest.Id == id);
                    if (!ActivateRequired(mod))
                    {
                        catalog.Failed.Add(id);
                        excluded.Add(id);
                        failed = true;
                        break;
                    }
                    if (mod.ActivateWorldBehavior != null)
                        activeBehavior.Add(mod);
                }
                if (!failed)
                    break;
                DeactivateWorldBehavior();
                game.Dispose();
            }

            foreach (var id in game.Result!.ActiveModIds)
            {
                var mod = catalog.Mods.Single(entry => entry.Manifest.Id == id);
                foreach (var feature in mod.OptionalWorldBehaviors)
                    if (ChangeBehavior(mod, feature.Value, true, feature.Key))
                        activeOptionalBehavior.Add((mod, feature.Key, feature.Value));
            }
            RefreshLiveBehavior();
        }
        catch (Exception exception)
        {
            DeactivateWorldBehavior();
            game.Dispose();
            report(new ModDiagnostic(ModFramework.PluginId, DiagnosticSeverity.Error, $"Could not apply world content: {exception}"));
        }
    }

    internal void EndWorld(bool shutdown = false)
    {
        DeactivateWorldBehavior();
        game.Dispose();
        if (shutdown)
        {
            foreach (var mod in liveBehavior.AsEnumerable().Reverse().ToArray())
                ChangeBehavior(mod, mod.ActivateLiveBehavior!, false);
            liveBehavior.Clear();
        }
        else
            RefreshLiveBehavior();
    }

    private void DeactivateWorldBehavior()
    {
        for (var index = activeOptionalBehavior.Count - 1; index >= 0; index--)
        {
            var feature = activeOptionalBehavior[index];
            ChangeBehavior(feature.Mod, feature.Activate, false, feature.Name);
        }
        activeOptionalBehavior.Clear();
        foreach (var mod in activeBehavior.AsEnumerable().Reverse().ToArray())
        {
            if (liveBehavior.Remove(mod))
                ChangeBehavior(mod, mod.ActivateLiveBehavior!, false);
            else
                ChangeBehavior(mod, mod.ActivateWorldBehavior!, false);
        }
        activeBehavior.Clear();
    }

    private bool ChangeBehavior(ModRegistration mod, Action<bool> change, bool enabled, string? optionalName = null)
    {
        try
        {
            change(enabled);
            return true;
        }
        catch (Exception exception)
        {
            var subject = optionalName == null ? "mod behavior" : $"optional feature '{optionalName}'";
            var severity = optionalName == null ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning;
            report(new ModDiagnostic(mod.Manifest.Id, severity,
                $"Could not {(enabled ? "activate" : "deactivate")} {subject}: {exception}", enabled ? "activation" : "deactivation"));
            if (enabled)
            {
                try { change(false); }
                catch (Exception cleanup)
                {
                    report(new ModDiagnostic(mod.Manifest.Id, severity, $"Activation cleanup for {subject} failed: {cleanup}"));
                }
            }
            return false;
        }
    }
}
