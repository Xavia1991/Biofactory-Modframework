using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;


namespace Biofactory.Modframework;

internal static class ExternalPluginPreferences
{
    internal const string FrameworkId = "biofactory.modframework";
    internal const string DiscoveryKey = "biofactory.modframework.bepinex-discovery.v1";
    private static string PathName => Path.Combine(BepInEx.Paths.ConfigPath, "biofactory.modframework.disabled-plugins.txt");

    internal static HashSet<string> Read()
    {
        try
        {
            return new HashSet<string>(File.ReadLines(PathName).Select(line => line.Trim())
                .Where(id => id.Length > 0 && !StringComparer.OrdinalIgnoreCase.Equals(id, FrameworkId)),
                StringComparer.OrdinalIgnoreCase);
        }
        catch (FileNotFoundException)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
        catch (DirectoryNotFoundException)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    internal static void Write(IEnumerable<string> disabled)
    {
        var path = PathName;
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        Directory.CreateDirectory(BepInEx.Paths.ConfigPath);
        try
        {
            File.WriteAllLines(temporary, disabled.OrderBy(id => id, StringComparer.OrdinalIgnoreCase));
            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
