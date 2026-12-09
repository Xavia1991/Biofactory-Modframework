using System;
using System.IO;
using System.Linq;
using System.Text;
using HarmonyLib;
using Newtonsoft.Json;

namespace Biofactory.Modframework;

internal static class SaveMods
{
    private const string Extension = ".modframework.json";

    internal static void Record(string path, FrameworkPlugin plugin)
    {
        var ids = plugin.ActiveModIds.Concat(plugin.ExternalPlugins.Select(mod => mod.Metadata.GUID))
            .Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        var sidecar = path + Extension;
        var temporary = $"{sidecar}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, JsonConvert.SerializeObject(ids, Formatting.Indented), new UTF8Encoding(false));
            if (File.Exists(sidecar))
                File.Replace(temporary, sidecar, null);
            else
                File.Move(temporary, sidecar);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Report(plugin, path, exception);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Report(plugin, path, exception);
            }
        }
    }

    internal static string[] Missing(string path, FrameworkPlugin plugin)
    {
        var sidecar = path + Extension;
        if (!File.Exists(sidecar))
            return Array.Empty<string>();
        try
        {
            var available = plugin.ExternalPlugins.Select(mod => mod.Metadata.GUID).ToHashSet(StringComparer.Ordinal);
            return (JsonConvert.DeserializeObject<string[]>(File.ReadAllText(sidecar)) ?? Array.Empty<string>())
                .Where(id => !string.IsNullOrWhiteSpace(id) && !available.Contains(id) &&
                    (!plugin.IsInstalled(id) || !plugin.IsEnabled(id)))
                .Distinct(StringComparer.Ordinal).ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            Report(plugin, path, exception);
            return Array.Empty<string>();
        }
    }

    private static void Report(FrameworkPlugin plugin, string path, Exception exception) =>
        plugin.Report(new ModDiagnostic(ModFramework.PluginId, DiagnosticSeverity.Warning,
            $"Could not process mod metadata for '{path}': {exception.Message}"));
}

[HarmonyPatch(typeof(SaveAndLoadSystem), "SaveToPath")]
internal static class RecordSaveModsPatch
{
    private static void Postfix(string path, bool __result)
    {
        if (__result)
            SaveMods.Record(path, FrameworkPlugin.Instance);
    }
}

[HarmonyPatch(typeof(SaveAndLoadSystem), nameof(SaveAndLoadSystem.LoadSave))]
internal static class MissingSaveModsPatch
{
    private static bool confirmed;

    private static bool Prefix(SaveAndLoadSystem __instance, SaveFile save)
    {
        if (confirmed)
            return true;
        var plugin = FrameworkPlugin.Instance;
        var missing = SaveMods.Missing(save.ToPath(), plugin);
        if (missing.Length == 0)
            return true;

        plugin.Report(new ModDiagnostic(ModFramework.PluginId, DiagnosticSeverity.Warning,
            $"Save '{save.SaveName}' used unavailable mods: {string.Join(", ", missing)}."));

        var disabled = missing.Where(plugin.IsInstalled).ToArray();
        Action? enable = null;
        if (disabled.Length > 0)
        {
            enable = () =>
            {
                foreach (var id in disabled)
                    plugin.SetEnabled(id, true);
                __instance.LoadSave(save);
            };
        }

        return !plugin.Screen.ConfirmMissing(missing, () =>
        {
            confirmed = true;
            try { __instance.LoadSave(save); }
            finally { confirmed = false; }
        }, enable);
    }
}
