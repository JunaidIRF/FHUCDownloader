using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace FHUCDownloader;

/// <summary>
/// Finds For Honor already on this PC: every Steam library (libraryfolders.vdf) and Ubisoft Connect's games folder.
/// Read-only and offline: it only looks at the registry and a few folders.
/// </summary>
static class ExistingInstall
{
    /// <summary>The first folder with For Honor in it, or null.</summary>
    public static string Find()
    {
        foreach (var dir in Candidates())
        {
            try
            {
                if (SteamEngine.IsGameFolder(dir)) return dir;
            }
            catch { /* a library on a drive that isn't there */ }
        }
        return null;
    }

    static IEnumerable<string> Candidates()
    {
        var steam = ReadRegistry(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath");
        if (!string.IsNullOrEmpty(steam))
        {
            foreach (var lib in SteamLibraries(steam.Replace('/', '\\')))
                yield return Path.Combine(lib, "steamapps", "common", "For Honor");
        }
        var ubisoft = ReadRegistry(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Ubisoft\Launcher", "InstallDir");
        if (!string.IsNullOrEmpty(ubisoft)) yield return Path.Combine(ubisoft, "games", "For Honor");
        yield return @"C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher\games\For Honor";
    }

    /// <summary>Steam's own folder plus every library listed in libraryfolders.vdf ("path" "D:\\SteamLibrary").</summary>
    static List<string> SteamLibraries(string steam)
    {
        var libraries = new List<string> { steam };
        try
        {
            var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                    libraries.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
        }
        catch { }
        return libraries.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    static string ReadRegistry(string key, string value)
    {
        try { return Registry.GetValue(key, value, null) as string; }
        catch { return null; }
    }
}
