using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using Biofactory.Simulation;
using HarmonyLib;
using Unity.Entities;
using UnityEngine.SceneManagement;

namespace Biofactory.Modframework;

[BepInPlugin(ModFramework.PluginId, "Biofactory Modframework", ModFramework.VersionString)]
public sealed class FrameworkPlugin : BaseUnityPlugin
{
    internal static readonly Version FrameworkVersion = Version.Parse(ModFramework.VersionString);
    internal static FrameworkPlugin Instance { get; private set; } = null!;

    private readonly List<ModRegistration> mods = new();
    private readonly List<ModDiagnostic> diagnostics = new();
    private readonly HashSet<string> disabled = new(StringComparer.Ordinal);
    private readonly HashSet<ModRegistration> activeBehavior = new();
    private readonly List<(ModRegistration Mod, string Name, Action<bool> Activate)> activeOptionalBehavior = new();
    private readonly HashSet<ModRegistration> liveBehavior = new();
    private ConfigEntry<string> disabledConfig = null!;
    private Harmony? harmony;
    private int? worldScene;

    internal GameContent Game { get; } = new();
    internal IReadOnlyList<ModRegistration> Mods => mods;
    internal IReadOnlyList<ModDiagnostic> Diagnostics => diagnostics;
    internal ModsScreen Screen { get; private set; } = null!;
    internal bool InWorld => worldScene.HasValue;
    internal ModTestRunner Tests { get; private set; } = null!;
    internal ExternalPluginManager BepInExPlugins { get; } = new();

    internal World? ReadyWorld
    {
        get
        {
            var world = World.DefaultGameObjectInjectionWorld;
            return InWorld && world is { IsCreated: true } &&
                world.GetExistingSystemManaged<SaveAndLoadSystem>()?.IsWorldLoaded == true ? world : null;
        }
    }

    internal string? TestRestriction(ModRegistration mod, ModTest test)
    {
        if (!IsInstalled(mod.Manifest.Id))
            return "The mod ID is ambiguous.";
        if (test.RequiresWorld && ReadyWorld == null)
            return "Open a world to run this test.";
        if (InWorld ? !IsActive(mod) : !IsEnabled(mod.Manifest.Id))
            return "The mod is inactive.";
        return null;
    }

    private void Awake()
    {
        Instance = this;
        Screen = new ModsScreen(this);
        Tests = new ModTestRunner(this, Logger);
        disabledConfig = Config.Bind("Mods", "Disabled", "", "Comma-separated IDs of disabled mods.");
        disabled.UnionWith(disabledConfig.Value.Split(',').Where(ContentKeys.IsPart));
        harmony = new Harmony(ModFramework.PluginId);
        harmony.PatchAll(typeof(FrameworkPlugin).Assembly);
        SceneManager.sceneUnloaded += SceneUnloaded;
        JsonPacks.Load(System.IO.Path.Combine(BepInEx.Paths.PluginPath, "BiofactoryModframework", "packs"), AddMod, Report);
    }

    private void Start() => RefreshLiveBehavior();

    private void Update() => Tests.Tick();

    internal void AddMod(ModRegistration mod) => mods.Add(mod);

    internal bool IsEnabled(string modId) => !disabled.Contains(modId);

    internal bool IsActive(ModRegistration mod) => mod.LiveOnly
        ? liveBehavior.Contains(mod)
        : Game.Result?.ActiveModIds.Contains(mod.Manifest.Id) == true;

    internal bool IsInstalled(string modId) => mods.Count(mod => mod.Manifest.Id == modId) == 1;

    internal IEnumerable<string> ActiveModIds => mods.Where(IsActive).Select(mod => mod.Manifest.Id);

    internal IEnumerable<PluginInfo> ExternalPlugins => Chainloader.PluginInfos.Values.Where(IsExternal);
    internal IEnumerable<PluginInfo> InstalledExternalPlugins => BepInExPlugins.Installed.Where(IsExternal);

    private bool IsExternal(PluginInfo plugin)
    {
        var id = plugin.Metadata.GUID;
        return !string.Equals(id, ModFramework.PluginId, StringComparison.OrdinalIgnoreCase) &&
            mods.All(mod => !string.Equals(mod.Manifest.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    internal void SetEnabled(string modId, bool enabled)
    {
        if (enabled)
            disabled.Remove(modId);
        else
            disabled.Add(modId);
        disabledConfig.Value = string.Join(",", disabled.OrderBy(id => id, StringComparer.Ordinal));
        RefreshLiveBehavior();
    }

    private void RefreshLiveBehavior()
    {
        var unique = mods.GroupBy(mod => mod.Manifest.Id, StringComparer.Ordinal).Where(group => group.Count() == 1)
            .Select(group => group.Single()).ToArray();
        var result = ContentRegistry.Resolve(Array.Empty<RegisteredContent>(), unique.Select(mod => mod.Content),
            disabled, FrameworkVersion);
        var desired = new List<ModRegistration>();
        var dependencies = new HashSet<string>(Game.Result?.ActiveModIds ?? Array.Empty<string>(), StringComparer.Ordinal);
        foreach (var id in result.ActiveModIds)
        {
            var mod = unique.Single(candidate => candidate.Manifest.Id == id);
            if (!mod.LiveOnly || mod.Manifest.Dependencies.Any(dependency => !dependencies.Contains(dependency)))
                continue;
            desired.Add(mod);
            dependencies.Add(id);
        }
        foreach (var mod in liveBehavior.Except(desired).ToArray())
        {
            ChangeBehavior(mod, mod.ActivateLiveBehavior!, false);
            liveBehavior.Remove(mod);
        }
        dependencies.ExceptWith(desired.Select(mod => mod.Manifest.Id));
        foreach (var mod in desired)
            if (mod.Manifest.Dependencies.All(dependencies.Contains) &&
                (liveBehavior.Contains(mod) || ChangeBehavior(mod, mod.ActivateLiveBehavior!, true)))
            {
                liveBehavior.Add(mod);
                dependencies.Add(mod.Manifest.Id);
            }
    }

    internal void BeginWorld(World world)
    {
        EndWorld();
        worldScene = SceneManager.GetActiveScene().handle;
        if (!Services.TryGet<DataRegistryManager>(out var manager) || manager == null ||
            !Services.TryGet<TechTree>(out var tree) || tree == null ||
            world.GetExistingSystemManaged<ItemToModuleSystem>() is not { } moduleSystem)
        {
            Report(new ModDiagnostic(ModFramework.PluginId, DiagnosticSeverity.Error, "Game registries were unavailable when opening the world."));
            return;
        }

        var excluded = new HashSet<string>(disabled, StringComparer.Ordinal);
        try
        {
            var definitions = mods.Select(mod => mod.Content).ToArray();
            while (true)
            {
                Game.Apply(manager, tree, moduleSystem, definitions, excluded, FrameworkVersion, Report);
                var failed = false;
                foreach (var id in Game.Result!.ActiveModIds)
                {
                    var mod = mods.Single(entry => entry.Manifest.Id == id);
                    if (mod.ActivateWorldBehavior == null)
                        continue;
                    if (ChangeBehavior(mod, mod.ActivateWorldBehavior, true))
                        activeBehavior.Add(mod);
                    else
                    {
                        excluded.Add(id);
                        failed = true;
                        break;
                    }
                }
                if (!failed)
                    break;
                DeactivateWorldBehavior();
            }

            foreach (var id in Game.Result!.ActiveModIds)
            {
                var mod = mods.Single(entry => entry.Manifest.Id == id);
                foreach (var feature in mod.OptionalWorldBehaviors)
                    if (ChangeBehavior(mod, feature.Value, true, feature.Key))
                        activeOptionalBehavior.Add((mod, feature.Key, feature.Value));
            }
            RefreshLiveBehavior();
        }
        catch (Exception exception)
        {
            DeactivateWorldBehavior();
            Game.Dispose();
            Report(new ModDiagnostic(ModFramework.PluginId, DiagnosticSeverity.Error, $"Could not apply world content: {exception}"));
        }
    }

    private void EndWorld()
    {
        Tests.Cancel("The world is changing.");
        Screen.Close();
        DeactivateWorldBehavior();
        Game.Dispose();
        worldScene = null;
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
        foreach (var mod in activeBehavior.Reverse().ToArray())
            ChangeBehavior(mod, mod.ActivateWorldBehavior!, false);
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
            Report(new ModDiagnostic(mod.Manifest.Id, severity,
                $"Could not {(enabled ? "activate" : "deactivate")} {subject}: {exception}"));
            if (enabled)
            {
                try { change(false); }
                catch (Exception cleanup)
                {
                    Report(new ModDiagnostic(mod.Manifest.Id, severity, $"Activation cleanup for {subject} failed: {cleanup}"));
                }
            }
            return false;
        }
    }

    internal void Report(ModDiagnostic diagnostic)
    {
        if (diagnostics.Any(existing => existing.ModId == diagnostic.ModId && existing.Message == diagnostic.Message))
            return;
        diagnostics.Add(diagnostic);
        switch (diagnostic.Severity)
        {
            case DiagnosticSeverity.Error:
                Logger.LogError(diagnostic);
                break;
            case DiagnosticSeverity.Warning:
                Logger.LogWarning(diagnostic);
                break;
            default:
                Logger.LogInfo(diagnostic);
                break;
        }
    }

    private void SceneUnloaded(Scene scene)
    {
        if (worldScene == scene.handle)
            EndWorld();
    }

    private void OnDestroy()
    {
        Tests.Cancel("The game is closing.");
        SceneManager.sceneUnloaded -= SceneUnloaded;
        DeactivateWorldBehavior();
        Game.Dispose();
        foreach (var mod in liveBehavior.Reverse().ToArray())
            ChangeBehavior(mod, mod.ActivateLiveBehavior!, false);
        harmony?.UnpatchSelf();
    }
}
