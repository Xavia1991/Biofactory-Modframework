using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;
using Mono.Cecil;

namespace Biofactory.Modframework;

public static class PluginDiscoveryPatcher
{
    private static readonly ManualLogSource Log = Logger.CreateLogSource("Biofactory Modframework startup");

    public static IEnumerable<string> TargetDLLs => Array.Empty<string>();

    public static void Patch(AssemblyDefinition assembly) { }

    public static void Finish()
    {
        try
        {
            new Harmony(ExternalPluginPreferences.FrameworkId + ".startup").Patch(
                AccessTools.Method(typeof(Chainloader), nameof(Chainloader.Start)),
                transpiler: new HarmonyMethod(typeof(PluginDiscoveryPatcher), nameof(InsertFilter)));
        }
        catch (Exception error)
        {
            Log.LogWarning($"Biofactory Modframework could not install restart-time plugin controls. {error}");
        }
    }

    private static IEnumerable<CodeInstruction> InsertFilter(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var indices = Enumerable.Range(0, code.Count).Where(index =>
            code[index].opcode == OpCodes.Call && code[index].operand is MethodInfo method &&
            method.DeclaringType == typeof(TypeLoader) && method.Name == nameof(TypeLoader.FindPluginTypes) &&
            method.ReturnType == typeof(Dictionary<string, List<PluginInfo>>)).ToArray();
        if (indices.Length != 1)
        {
            Log.LogWarning("Biofactory Modframework could not identify BepInEx plugin discovery. Restart controls are unavailable.");
            return code;
        }

        // Filter after the discovery cache is read and before BepInEx resolves dependencies.
        code.Insert(indices[0] + 1, new CodeInstruction(OpCodes.Call,
            AccessTools.Method(typeof(PluginDiscoveryPatcher), nameof(Filter))));
        return code;
    }

    private static Dictionary<string, List<PluginInfo>> Filter(Dictionary<string, List<PluginInfo>> discovered)
    {
        HashSet<string> disabled;
        try
        {
            disabled = ExternalPluginPreferences.Read();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.LogWarning($"Biofactory Modframework could not read restart-time plugin settings. {error.Message}");
            return discovered;
        }

        var catalog = discovered.Values.SelectMany(plugins => plugins).ToArray();
        AppDomain.CurrentDomain.SetData(ExternalPluginPreferences.DiscoveryKey, (catalog, disabled.ToArray()));
        foreach (var list in discovered.Values)
            list.RemoveAll(plugin => disabled.Contains(plugin.Metadata.GUID));
        foreach (var plugin in catalog.Where(plugin => disabled.Contains(plugin.Metadata.GUID))
            .GroupBy(plugin => plugin.Metadata.GUID, StringComparer.OrdinalIgnoreCase))
            Log.LogInfo($"Biofactory Modframework skipped BepInEx plugin '{plugin.Key}' for this launch.");

        return discovered;
    }
}
