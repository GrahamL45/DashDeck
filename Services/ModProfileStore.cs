using System.IO.Compression;
using System.Text.Json;
using DashDeck.Models;

namespace DashDeck.Services;

internal sealed class ModProfileStore
{
    private sealed record Manifest(string Name, DateTime CreatedAt);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    internal static string RootDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DashDeck", "ModProfiles");

    public IReadOnlyList<ModProfile> GetProfiles()
    {
        if (!Directory.Exists(RootDirectory))
            return [];

        return Directory.EnumerateDirectories(RootDirectory)
            .Select(directory =>
            {
                var manifestPath = Path.Combine(directory, "profile.json");
                if (!File.Exists(manifestPath))
                    return null;

                var manifest = JsonSerializer.Deserialize<Manifest>(
                    File.ReadAllText(manifestPath), JsonOptions)
                    ?? throw new InvalidDataException($"Invalid mod profile: {manifestPath}");
                var id = Path.GetFileName(directory);
                var modDirectory = Path.Combine(directory, "mods");
                var count = Directory.Exists(modDirectory)
                    ? Directory.EnumerateFiles(modDirectory, "*.geode").Count()
                    : 0;
                return new ModProfile(id, manifest.Name, count);
            })
            .Where(profile => profile is not null)
            .Select(profile => profile!)
            .OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    public ModProfile Create(string name, string modsDirectory)
    {
        name = name.Trim();
        if (name.Length is 0 or > 50 || name.Any(char.IsControl))
            throw new ArgumentException("Profile names must be between 1 and 50 characters.", nameof(name));
        if (GetProfiles().Any(profile => profile.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new IOException($"A mod profile named \"{name}\" already exists.");
        if (!Directory.Exists(modsDirectory))
            throw new DirectoryNotFoundException($"The Geode mods folder does not exist: {modsDirectory}");

        var id = Guid.NewGuid().ToString("N");
        var profileDirectory = Path.Combine(RootDirectory, id);
        var profileModsDirectory = Path.Combine(profileDirectory, "mods");
        Directory.CreateDirectory(profileModsDirectory);

        var modFiles = Directory.EnumerateFiles(modsDirectory, "*.geode").ToArray();
        foreach (var file in modFiles)
            File.Copy(file, Path.Combine(profileModsDirectory, Path.GetFileName(file)));

        File.WriteAllText(
            Path.Combine(profileDirectory, "profile.json"),
            JsonSerializer.Serialize(new Manifest(name, DateTime.Now), JsonOptions));

        return new ModProfile(id, name, modFiles.Length);
    }

    public void Apply(ModProfile profile, string modsDirectory)
    {
        var profileDirectory = GetProfileDirectory(profile.Id);
        var profileModsDirectory = Path.Combine(profileDirectory, "mods");
        if (!Directory.Exists(profileModsDirectory))
            throw new InvalidDataException($"The mod profile has no package snapshot: {profile.Name}");

        Directory.CreateDirectory(modsDirectory);
        var currentFiles = Directory.EnumerateFiles(modsDirectory, "*.geode").ToArray();
        var wantedFiles = Directory.EnumerateFiles(profileModsDirectory, "*.geode").ToArray();
        var stageDirectory = Path.Combine(modsDirectory, $".dashdeck-profile-{Guid.NewGuid():N}");
        var stagedModsDirectory = Path.Combine(stageDirectory, "new");
        var backupDirectory = Path.Combine(stageDirectory, "backup");
        Directory.CreateDirectory(stagedModsDirectory);
        Directory.CreateDirectory(backupDirectory);

        var changedFiles = currentFiles
            .Select(file => Path.GetFileName(file)!)
            .Concat(wantedFiles.Select(file => Path.GetFileName(file)!))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var preserveStage = false;

        try
        {
            foreach (var file in wantedFiles)
                File.Copy(file, Path.Combine(stagedModsDirectory, Path.GetFileName(file)));
            foreach (var file in currentFiles)
                File.Copy(file, Path.Combine(backupDirectory, Path.GetFileName(file)));

            foreach (var file in currentFiles)
                File.Delete(file);
            foreach (var file in Directory.EnumerateFiles(stagedModsDirectory, "*.geode"))
                File.Move(file, Path.Combine(modsDirectory, Path.GetFileName(file)));
        }
        catch (Exception applyError) when (applyError is IOException or UnauthorizedAccessException)
        {
            try
            {
                foreach (var fileName in changedFiles)
                {
                    var destination = Path.Combine(modsDirectory, fileName);
                    if (File.Exists(destination))
                        File.Delete(destination);
                }

                foreach (var backup in Directory.EnumerateFiles(backupDirectory, "*.geode"))
                    File.Copy(backup, Path.Combine(modsDirectory, Path.GetFileName(backup)));
            }
            catch (Exception rollbackError) when (rollbackError is IOException or UnauthorizedAccessException)
            {
                preserveStage = true;
                throw new AggregateException(
                    $"Could not fully apply or roll back mod profile \"{profile.Name}\". Recovery files are in {stageDirectory}.",
                    applyError, rollbackError);
            }

            throw;
        }
        finally
        {
            if (!preserveStage && Directory.Exists(stageDirectory))
                Directory.Delete(stageDirectory, recursive: true);
        }
    }

    public void Delete(ModProfile profile)
    {
        var directory = GetProfileDirectory(profile.Id);
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    public void Export(ModProfile profile, string archivePath)
    {
        var profileDirectory = GetProfileDirectory(profile.Id);
        if (!File.Exists(Path.Combine(profileDirectory, "profile.json"))
            || !Directory.Exists(Path.Combine(profileDirectory, "mods")))
            throw new InvalidDataException($"The mod profile is incomplete: {profile.Name}");

        using var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create);
        archive.CreateEntryFromFile(Path.Combine(profileDirectory, "profile.json"), "profile.json");
        foreach (var modFile in Directory.EnumerateFiles(Path.Combine(profileDirectory, "mods"), "*.geode"))
            archive.CreateEntryFromFile(modFile, $"mods/{Path.GetFileName(modFile)}");
    }

    public ModProfile Import(string archivePath)
    {
        var file = new FileInfo(archivePath);
        if (!file.Exists)
            throw new FileNotFoundException("The selected mod profile archive does not exist.", archivePath);
        if (file.Length > 2L * 1024 * 1024 * 1024)
            throw new InvalidDataException("Mod profile archives must be 2 GB or smaller.");

        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count is 0 or > 1001)
            throw new InvalidDataException("The archive has an invalid number of entries.");

        var manifestEntry = archive.GetEntry("profile.json")
            ?? throw new InvalidDataException("The archive does not contain profile.json.");
        var manifestBytes = ReadEntry(manifestEntry, 1024 * 1024);
        var manifest = JsonSerializer.Deserialize<Manifest>(manifestBytes, JsonOptions)
            ?? throw new InvalidDataException("The profile manifest is invalid.");
        if (string.IsNullOrWhiteSpace(manifest.Name))
            throw new InvalidDataException("The profile name in the archive is invalid.");
        var name = manifest.Name.Trim();
        if (name.Length is 0 or > 50 || name.Any(char.IsControl))
            throw new InvalidDataException("The profile name in the archive is invalid.");
        if (GetProfiles().Any(profile => profile.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new IOException($"A mod profile named \"{name}\" already exists.");

        var modEntries = new List<(ZipArchiveEntry Entry, string Name)>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = manifestBytes.Length;
        foreach (var entry in archive.Entries)
        {
            if (ReferenceEquals(entry, manifestEntry))
                continue;

            if (entry.FullName.Equals("mods/", StringComparison.Ordinal))
                continue;
            if (!entry.FullName.StartsWith("mods/", StringComparison.Ordinal)
                || entry.FullName.Contains('\\')
                || entry.FullName[5..].Contains('/')
                || entry.FullName[5..].Contains(':')
                || !Path.GetExtension(entry.FullName).Equals(".geode", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Unexpected path in mod profile archive: {entry.FullName}");

            var modName = entry.FullName[5..];
            if (modName.Length == 0 || !seenNames.Add(modName))
                throw new InvalidDataException($"Duplicate or invalid mod package name: {modName}");
            if (entry.Length > 1024L * 1024 * 1024)
                throw new InvalidDataException($"Mod package exceeds the 1 GB limit: {modName}");

            totalBytes += entry.Length;
            if (totalBytes > 4L * 1024 * 1024 * 1024)
                throw new InvalidDataException("The expanded profile exceeds the 4 GB limit.");
            modEntries.Add((entry, modName));
        }

        var id = Guid.NewGuid().ToString("N");
        var tempDirectory = Path.Combine(RootDirectory, $".import-{id}");
        var modsDirectory = Path.Combine(tempDirectory, "mods");
        Directory.CreateDirectory(modsDirectory);
        try
        {
            File.WriteAllBytes(Path.Combine(tempDirectory, "profile.json"), manifestBytes);
            foreach (var (entry, modName) in modEntries)
            {
                using var input = entry.Open();
                using var output = File.Create(Path.Combine(modsDirectory, modName));
                input.CopyTo(output);
            }

            var destination = GetProfileDirectory(id);
            Directory.Move(tempDirectory, destination);
            return new ModProfile(id, name, modEntries.Count);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, recursive: true);
        }
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry, int maxBytes)
    {
        if (entry.Length > maxBytes)
            throw new InvalidDataException("The profile manifest exceeds the size limit.");
        using var input = entry.Open();
        using var output = new MemoryStream((int)Math.Min(entry.Length, maxBytes));
        var buffer = new byte[8192];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (output.Length + read > maxBytes)
                throw new InvalidDataException("The profile manifest exceeds the size limit.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static string GetProfileDirectory(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _))
            throw new ArgumentException("Invalid mod profile identifier.", nameof(id));
        return Path.Combine(RootDirectory, id);
    }
}
