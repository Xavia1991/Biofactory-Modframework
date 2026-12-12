using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;

namespace Biofactory.Modframework;

internal sealed class ExternalPluginManager
{
    private readonly Dictionary<string, PluginInfo>? catalog;
    private readonly HashSet<string> disabledAtLaunch = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> disabledForRestart = new(StringComparer.OrdinalIgnoreCase);

    internal ExternalPluginManager()
    {
        if (AppDomain.CurrentDomain.GetData(ExternalPluginPreferences.DiscoveryKey) is not
            (PluginInfo[] discovered, string[] suppressed))
            return;

        catalog = discovered.Where(AppliesToThisGame)
            .GroupBy(plugin => plugin.Metadata.GUID, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(plugin => plugin.Metadata.Version).First(),
                StringComparer.OrdinalIgnoreCase);
        disabledAtLaunch.UnionWith(suppressed);
        disabledForRestart.UnionWith(suppressed);
    }

    internal bool CanControl => catalog != null;

    internal IEnumerable<PluginInfo> Installed
    {
        get
        {
            var loaded = Chainloader.PluginInfos.Values;
            if (catalog == null)
                return loaded;
            return loaded.Concat(catalog.Values).GroupBy(plugin => plugin.Metadata.GUID, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First());
        }
    }

    internal bool IsEnabledForRestart(string id) => !disabledForRestart.Contains(id);
    internal bool WasDisabledAtLaunch(string id) => disabledAtLaunch.Contains(id);
    internal bool IsKnown(string id) => catalog?.ContainsKey(id) == true;

    internal bool IsLoaded(string id) => Chainloader.PluginInfos.Values.Any(plugin =>
        string.Equals(plugin.Metadata.GUID, id, StringComparison.OrdinalIgnoreCase) && plugin.Instance != null);

    internal string? SetEnabledForRestart(string id, bool enabled)
    {
        if (catalog?.ContainsKey(id) != true || string.Equals(id, ModFramework.PluginId, StringComparison.OrdinalIgnoreCase))
            return "The selected plugin cannot be changed through the startup patcher.";

        var next = new HashSet<string>(disabledForRestart, StringComparer.OrdinalIgnoreCase);
        if (enabled)
            next.Remove(id);
        else
            next.Add(id);
        try
        {
            ExternalPluginPreferences.Write(next);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return $"Could not save the restart setting. {error.Message}";
        }
        disabledForRestart.Clear();
        disabledForRestart.UnionWith(next);
        return null;
    }

    private static bool AppliesToThisGame(PluginInfo plugin) =>
        !plugin.Processes.Any() || plugin.Processes.Any(process =>
            string.Equals(Path.GetFileNameWithoutExtension(process.ProcessName),
                Path.GetFileNameWithoutExtension(BepInEx.Paths.ExecutablePath), StringComparison.OrdinalIgnoreCase));
}
