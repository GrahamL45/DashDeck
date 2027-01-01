using Microsoft.Win32;
using System.Text.RegularExpressions;

namespace DashDeck.Services;

internal static class GamePaths
{
    private const string GameFolderName = "Geometry Dash";

    public static string FindGameDirectory()
    {
        var candidates = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Steam", "steamapps", "common", GameFolderName)
        };

        var steamPath = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?
            .GetValue("SteamPath") as string;
        if (!string.IsNullOrWhiteSpace(steamPath))
        {
            steamPath = steamPath.Replace('/', '\\');
            candidates.Add(Path.Combine(steamPath, "steamapps", "common", GameFolderName));

            var libraryFile = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
            if (File.Exists(libraryFile))
            {
                var libraryData = File.ReadAllText(libraryFile);
                foreach (Match match in Regex.Matches(libraryData, "\"path\"\\s+\"([^\"]+)\""))
                {
                    var library = match.Groups[1].Value.Replace(@"\\", @"\");
                    candidates.Add(Path.Combine(library, "steamapps", "common", GameFolderName));
                }
            }
        }

        return candidates.FirstOrDefault(path => File.Exists(Path.Combine(path, "GeometryDash.exe"))
            || File.Exists(Path.Combine(path, "Geode.dll"))) ?? "";
    }

    public static string FindModsDirectory(string gameDirectory)
    {
        var candidates = new[]
        {
            string.IsNullOrWhiteSpace(gameDirectory) ? "" : Path.Combine(gameDirectory, "geode", "mods"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GeometryDash", "geode", "mods")
        }.Where(Directory.Exists).ToArray();

        return candidates
            .OrderByDescending(path => Directory.EnumerateFiles(path, "*.geode").Any())
            .FirstOrDefault() ?? (string.IsNullOrWhiteSpace(gameDirectory)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "GeometryDash", "geode", "mods")
                : Path.Combine(gameDirectory, "geode", "mods"));
    }

    public static string FindTexturePacksDirectory(string gameDirectory)
    {
        var candidates = new[]
        {
            string.IsNullOrWhiteSpace(gameDirectory) ? "" : Path.Combine(gameDirectory, "geode", "config",
                "geode.texture-loader", "packs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GeometryDash", "geode", "config", "geode.texture-loader", "packs")
        };

        return candidates.FirstOrDefault(Directory.Exists) ?? candidates.First(path => path.Length > 0);
    }
}
