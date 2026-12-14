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

    private readonly ModCatalog catalog = new();
    private ModLifecycle lifecycle = null!;
    private readonly List<ModDiagnostic> diagnostics = new();
    private bool readyAnnounced;
    internal string[] PendingSaveMods { get; set; } = Array.Empty<string>();
    private ConfigEntry<string> disabledConfig = null!;
    private Harmony? harmony;
    private int? worldScene;

    internal GameContent Game { get; } = new();
    internal IReadOnlyList<ModRegistration> Mods => catalog.Mods;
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
        lifecycle = new ModLifecycle(catalog, Game, Report);
        Screen = new ModsScreen(this);
        Tests = new ModTestRunner(this, Logger);
        disabledConfig = Config.Bind("Mods", "Disabled", "", "Comma-separated IDs of disabled mods.");
        catalog.Disabled.UnionWith(disabledConfig.Value.Split(',').Where(ContentKeys.IsPart));
        harmony = new Harmony(ModFramework.PluginId);
        harmony.PatchAll(typeof(FrameworkPlugin).Assembly);
        SceneManager.sceneUnloaded += SceneUnloaded;
        JsonPacks.Load(System.IO.Path.Combine(BepInEx.Paths.PluginPath, "BiofactoryModframework", "packs"), AddMod, Report);
    }

    private void Start() => lifecycle.RefreshLiveBehavior();

    private void Update()
    {
        if (!readyAnnounced && Game.Applied && ReadyWorld is { } world)
        {
            readyAnnounced = true;
            ModFramework.NotifyWorldReady(world);
        }
        Tests.Tick();
    }

    internal void AddMod(ModRegistration mod) => catalog.Mods.Add(mod);

    internal bool IsEnabled(string modId) => !catalog.Disabled.Contains(modId);

    internal bool IsActive(ModRegistration mod) => lifecycle.IsActive(mod);

    internal bool IsInstalled(string modId) => catalog.Mods.Count(mod => mod.Manifest.Id == modId) == 1;

    internal IEnumerable<string> ActiveModIds => catalog.Mods.Where(IsActive).Select(mod => mod.Manifest.Id);

    internal IEnumerable<PluginInfo> ExternalPlugins => Chainloader.PluginInfos.Values.Where(plugin => plugin.Instance != null && IsExternal(plugin));
    internal IEnumerable<PluginInfo> InstalledExternalPlugins => BepInExPlugins.Installed.Where(IsExternal);

    private bool IsExternal(PluginInfo plugin)
    {
        var id = plugin.Metadata.GUID;
        return !string.Equals(id, ModFramework.PluginId, StringComparison.OrdinalIgnoreCase) &&
            catalog.Mods.All(mod => !string.Equals(mod.Manifest.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    internal void SetEnabled(string modId, bool enabled)
    {
        catalog.Failed.Remove(modId);
        if (enabled)
            catalog.Disabled.Remove(modId);
        else
            catalog.Disabled.Add(modId);
        disabledConfig.Value = string.Join(",", catalog.Disabled.OrderBy(id => id, StringComparer.Ordinal));
        lifecycle.RefreshLiveBehavior();
    }

    internal IReadOnlyDictionary<string, string> AvailabilityIssues() =>
        catalog.AvailabilityIssues(Game, ReadyWorld?.GetExistingSystemManaged<ItemToModuleSystem>());

    internal void BeginWorld(World world)
    {
        EndWorld();
        worldScene = SceneManager.GetActiveScene().handle;
        if (!Services.TryGet<DataRegistryManager>(out var manager) || manager == null ||
            !Services.TryGet<TechTree>(out var tree) || tree == null ||
            world.GetExistingSystemManaged<ItemToModuleSystem>() is not { } moduleSystem)
        {
            Report(new ModDiagnostic(ModFramework.PluginId, DiagnosticSeverity.Error, "Game registries were unavailable when opening the world."));
            CheckSaveActivation();
            return;
        }

        lifecycle.ApplyWorld(manager, tree, moduleSystem);
        CheckSaveActivation();
    }

    private void CheckSaveActivation()
    {
        var unavailable = PendingSaveMods.Except(ActiveModIds, StringComparer.Ordinal).ToArray();
        PendingSaveMods = Array.Empty<string>();
        if (unavailable.Length > 0)
            Report(new ModDiagnostic(ModFramework.PluginId, DiagnosticSeverity.Warning,
                $"Save requirements failed during world activation: {string.Join(", ", unavailable)}.", "save-activation"));
    }

    private void EndWorld()
    {
        if (readyAnnounced)
            ModFramework.NotifyWorldClosing();
        readyAnnounced = false;
        Tests.Cancel("The world is changing.");
        Screen.Close();
        worldScene = null;
        lifecycle.EndWorld();
    }

    internal void Report(ModDiagnostic diagnostic)
    {
        if (diagnostics.Any(existing => existing.ModId == diagnostic.ModId && existing.Code == diagnostic.Code &&
            existing.Message == diagnostic.Message))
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
        if (readyAnnounced)
            ModFramework.NotifyWorldClosing();
        Tests.Cancel("The game is closing.");
        SceneManager.sceneUnloaded -= SceneUnloaded;
        lifecycle.EndWorld(shutdown: true);
        harmony?.UnpatchSelf();
    }
}
