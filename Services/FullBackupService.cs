using System.IO.Compression;
using System.Text.Json;
using DashDeck.Models;

namespace DashDeck.Services;

internal sealed class FullBackupService
{
    private sealed record ProfileManifest(string Name, DateTime CreatedAt);
    private const int MaximumEntries = 50000;
    private const long MaximumArchiveBytes = 4L * 1024 * 1024 * 1024;
    private const long MaximumExpandedBytes = 8L * 1024 * 1024 * 1024;

    public void Create(string archivePath, AppSettings settings)
    {
        var fullArchivePath = Path.GetFullPath(archivePath);
        var archiveDirectory = Path.GetDirectoryName(fullArchivePath)
            ?? throw new InvalidOperationException("The backup path has no parent directory.");
        Directory.CreateDirectory(archiveDirectory);
        var temporaryPath = $"{fullArchivePath}.{Guid.NewGuid():N}.tmp";

        try
        {
            using (var file = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
            {
                AddBytes(archive, "settings.json", File.ReadAllBytes(SettingsStore.SettingsPath));
                AddProfiles(archive);
                AddPackTree(archive, "packs/enabled", settings.TexturePacksDirectory);
                AddPackTree(archive, "packs/disabled", $"{settings.TexturePacksDirectory}.DashDeckDisabled");
            }

            var fileInfo = new FileInfo(temporaryPath);
            if (fileInfo.Length > MaximumArchiveBytes)
                throw new InvalidDataException("DashDeck backups must be 4 GB or smaller.");
            File.Move(temporaryPath, fullArchivePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    public string Restore(string archivePath)
    {
        var archiveFile = new FileInfo(archivePath);
        if (!archiveFile.Exists)
            throw new FileNotFoundException("The selected DashDeck backup does not exist.", archivePath);
        if (archiveFile.Length > MaximumArchiveBytes)
            throw new InvalidDataException("DashDeck backups must be 4 GB or smaller.");

        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count is 0 or > MaximumEntries)
            throw new InvalidDataException("The backup has an invalid number of entries.");

        var entries = ValidateEntries(archive);
        var settingsEntry = entries.SingleOrDefault(entry => entry.FullName == "settings.json")
            ?? throw new InvalidDataException("The backup does not contain settings.json.");
        var settingsBytes = ReadEntry(settingsEntry, 2 * 1024 * 1024);
        var restoredSettings = JsonSerializer.Deserialize<AppSettings>(settingsBytes)
            ?? throw new InvalidDataException("The settings in the backup are invalid.");
        restoredSettings.TexturePackInstallRecords ??= [];
        restoredSettings.MicrophoneDeviceId ??= "";
        if (string.IsNullOrWhiteSpace(restoredSettings.TexturePacksDirectory))
            throw new InvalidDataException("The backup does not specify a texture-packs folder.");
        restoredSettings.TexturePacksDirectory = Path.GetFullPath(restoredSettings.TexturePacksDirectory);
        if (string.Equals(Path.GetPathRoot(restoredSettings.TexturePacksDirectory),
                restoredSettings.TexturePacksDirectory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The backup cannot restore texture packs to a drive root.");

        var profileRoot = ModProfileStore.RootDirectory;
        var enabledRoot = restoredSettings.TexturePacksDirectory;
        var disabledRoot = $"{enabledRoot}.DashDeckDisabled";
        var profileStage = Path.Combine(profileRoot, $".restore-{Guid.NewGuid():N}");
        var enabledStage = Path.Combine(Path.GetDirectoryName(enabledRoot)!, $".dashdeck-restore-{Guid.NewGuid():N}");
        var disabledStage = Path.Combine(Path.GetDirectoryName(disabledRoot)!, $".dashdeck-restore-{Guid.NewGuid():N}");
        var committed = new List<(string Path, bool IsDirectory)>();
        var preserveStage = false;

        try
        {
            Directory.CreateDirectory(profileRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(enabledRoot)!);
            Directory.CreateDirectory(Path.GetDirectoryName(disabledRoot)!);
            Directory.CreateDirectory(profileStage);
            Directory.CreateDirectory(enabledStage);
            Directory.CreateDirectory(disabledStage);
            var importedProfileNames = ImportProfiles(entries, profileStage);
            var packItems = ImportPacks(
                entries, enabledStage, disabledStage, enabledRoot, disabledRoot, restoredSettings);
            foreach (var stagedProfile in Directory.EnumerateDirectories(profileStage))
            {
                var destination = Path.Combine(profileRoot, Path.GetFileName(stagedProfile));
                Directory.Move(stagedProfile, destination);
                committed.Add((destination, true));
            }

            foreach (var (stagedPath, destinationPath, isDirectory) in packItems)
            {
                if (isDirectory)
                    Directory.Move(stagedPath, destinationPath);
                else
                    File.Move(stagedPath, destinationPath);
                committed.Add((destinationPath, isDirectory));
            }

            SettingsStore.Save(restoredSettings);
            return $"Restored settings, {importedProfileNames.Count} mod profile(s), and {packItems.Count} texture-pack item(s).";
        }
        catch (Exception restoreError)
        {
            try
            {
                foreach (var (path, isDirectory) in committed.AsEnumerable().Reverse())
                {
                    if (isDirectory && Directory.Exists(path))
                        Directory.Delete(path, recursive: true);
                    else if (!isDirectory && File.Exists(path))
                        File.Delete(path);
                }
            }
            catch (Exception rollbackError) when (rollbackError is IOException or UnauthorizedAccessException)
            {
                preserveStage = true;
                throw new AggregateException(
                    $"Restore failed and could not fully roll back. Check the original destination folders and recovery stages {profileStage}, {enabledStage}, and {disabledStage}.",
                    restoreError, rollbackError);
            }

            throw;
        }
        finally
        {
            if (!preserveStage)
            {
                DeleteStage(profileStage);
                DeleteStage(enabledStage);
                DeleteStage(disabledStage);
            }
        }
    }

    private static void AddProfiles(ZipArchive archive)
    {
        if (!Directory.Exists(ModProfileStore.RootDirectory))
            return;

        foreach (var profileDirectory in Directory.EnumerateDirectories(ModProfileStore.RootDirectory))
        {
            if ((File.GetAttributes(profileDirectory) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Backup cannot include linked mod profiles: {profileDirectory}");
            var id = Path.GetFileName(profileDirectory);
            if (!Guid.TryParseExact(id, "N", out _))
                continue;
            var manifestPath = Path.Combine(profileDirectory, "profile.json");
            if (!File.Exists(manifestPath))
                continue;
            archive.CreateEntryFromFile(manifestPath, $"profiles/{id}/profile.json");
            var modsDirectory = Path.Combine(profileDirectory, "mods");
            if (!Directory.Exists(modsDirectory))
                continue;
            if ((File.GetAttributes(modsDirectory) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Backup cannot include linked mod folders: {modsDirectory}");
            foreach (var modPath in Directory.EnumerateFiles(modsDirectory, "*.geode"))
            {
                if ((File.GetAttributes(modPath) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException($"Backup cannot include linked mod packages: {modPath}");
                archive.CreateEntryFromFile(modPath, $"profiles/{id}/mods/{Path.GetFileName(modPath)}");
            }
        }
    }

    private static void AddPackTree(ZipArchive archive, string archiveRoot, string sourceRoot)
    {
        if (!Directory.Exists(sourceRoot))
            return;
        if ((File.GetAttributes(sourceRoot) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"Backup cannot include a linked texture-pack folder: {sourceRoot}");

        foreach (var item in Directory.EnumerateFileSystemEntries(sourceRoot))
        {
            var attributes = File.GetAttributes(item);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Backup cannot include linked texture-pack items: {item}");
            AddPackItem(archive, archiveRoot, item, Path.GetFileName(item));
        }
    }

    private static void AddPackItem(ZipArchive archive, string archiveRoot, string path, string entryName)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"Backup cannot include linked texture-pack items: {path}");
        var archivePath = $"{archiveRoot}/{entryName}";
        if ((attributes & FileAttributes.Directory) == 0)
        {
            archive.CreateEntryFromFile(path, archivePath);
            return;
        }

        archive.CreateEntry($"{archivePath}/");
        foreach (var child in Directory.EnumerateFileSystemEntries(path))
            AddPackItem(archive, archiveRoot, child, $"{entryName}/{Path.GetFileName(child)}");
    }

    private static void AddBytes(ZipArchive archive, string path, byte[] bytes)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        using var output = entry.Open();
        output.Write(bytes);
    }

    private static List<ZipArchiveEntry> ValidateEntries(ZipArchive archive)
    {
        long expandedBytes = 0;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<ZipArchiveEntry>(archive.Entries.Count);
        foreach (var entry in archive.Entries)
        {
            var isDirectory = entry.FullName.EndsWith('/');
            var path = isDirectory ? entry.FullName[..^1] : entry.FullName;
            var parts = path.Split('/');
            if (path.Length == 0 || path.Contains('\\') || path.Contains(':')
                || path.StartsWith('/') || parts.Any(part => part is "" or "." or "..")
                || !names.Add(entry.FullName))
                throw new InvalidDataException($"Unsafe or duplicate path in backup: {entry.FullName}");
            var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixType == 0xA000)
                throw new InvalidDataException($"Linked files are not allowed in backups: {entry.FullName}");

            if (!isDirectory)
            {
                if (entry.Length > MaximumExpandedBytes - expandedBytes)
                    throw new InvalidDataException("The backup expands beyond the 8 GB safety limit.");
                expandedBytes += entry.Length;
                if (parts[0] == "settings.json")
                {
                    if (parts.Length != 1)
                        throw new InvalidDataException($"Unexpected path in backup: {entry.FullName}");
                }
                else if (parts[0] == "profiles")
                {
                    ValidateProfilePath(parts, entry.FullName);
                }
                else if (parts[0] == "packs")
                {
                    ValidatePackPath(parts, entry.FullName);
                }
                else
                {
                    throw new InvalidDataException($"Unexpected path in backup: {entry.FullName}");
                }
            }
            else if (parts[0] == "packs")
            {
                ValidatePackPath(parts, entry.FullName);
            }
            else
            {
                throw new InvalidDataException($"Unexpected directory in backup: {entry.FullName}");
            }
            entries.Add(entry);
        }

        return entries;
    }

    private static void ValidateProfilePath(string[] parts, string entryName)
    {
        var validManifest = parts.Length == 3 && parts[2] == "profile.json";
        var validMod = parts.Length == 4 && parts[2] == "mods"
        && Path.GetExtension(parts[3]).Equals(".geode", StringComparison.OrdinalIgnoreCase);
        if (parts.Length < 3 || !Guid.TryParseExact(parts[1], "N", out _)
        || (!validManifest && !validMod))
        throw new InvalidDataException($"Unexpected profile path in backup: {entryName}");
    }

    private static void ValidatePackPath(string[] parts, string entryName)
    {
        if (parts.Length < 3 || parts[0] != "packs"
            || parts[1] is not ("enabled" or "disabled")
            || parts.Skip(2).Any(part => part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidDataException($"Unexpected texture-pack path in backup: {entryName}");
    }

    private static List<string> ImportProfiles(IReadOnlyList<ZipArchiveEntry> entries, string stageRoot)
    {
        var profiles = entries.Where(entry => entry.FullName.StartsWith("profiles/", StringComparison.Ordinal))
            .GroupBy(entry => entry.FullName.Split('/')[1], StringComparer.OrdinalIgnoreCase);
        var existingNames = GetProfileNames();
        var importedNames = new List<string>();
        foreach (var profile in profiles)
        {
            var manifestEntry = profile.SingleOrDefault(entry => entry.FullName.EndsWith("/profile.json", StringComparison.Ordinal))
                ?? throw new InvalidDataException($"Profile {profile.Key} has no manifest.");
            var manifest = JsonSerializer.Deserialize<ProfileManifest>(ReadEntry(manifestEntry, 1024 * 1024))
                ?? throw new InvalidDataException($"Profile {profile.Key} has an invalid manifest.");
            var name = UniqueName(ValidateProfileName(manifest.Name), existingNames, 50);
            existingNames.Add(name);
            importedNames.Add(name);
            var newId = Guid.NewGuid().ToString("N");
            var destination = Path.Combine(stageRoot, newId);
            var modsDestination = Path.Combine(destination, "mods");
            Directory.CreateDirectory(modsDestination);
            File.WriteAllText(
                Path.Combine(destination, "profile.json"),
                JsonSerializer.Serialize(new ProfileManifest(name, manifest.CreatedAt)));

            foreach (var modEntry in profile.Where(entry => !entry.FullName.EndsWith('/')
                         && entry.FullName.Contains("/mods/", StringComparison.Ordinal)))
            {
                var fileName = modEntry.FullName.Split('/')[3];
                using var input = modEntry.Open();
                using var output = File.Create(Path.Combine(modsDestination, fileName));
                CopyEntry(modEntry, input, output);
            }
        }

        return importedNames;
    }

    private static List<(string StagedPath, string DestinationPath, bool IsDirectory)> ImportPacks(
        IReadOnlyList<ZipArchiveEntry> entries,
        string enabledStage,
        string disabledStage,
        string enabledRoot,
        string disabledRoot,
        AppSettings restoredSettings)
    {
        var packEntries = entries.Where(entry => entry.FullName.StartsWith("packs/", StringComparison.Ordinal));
        var items = packEntries.GroupBy(entry =>
        {
            var parts = entry.FullName.TrimEnd('/').Split('/');
            return $"{parts[1]}/{parts[2]}";
        }, StringComparer.OrdinalIgnoreCase);
        var results = new List<(string StagedPath, string DestinationPath, bool IsDirectory)>();
        foreach (var item in items)
        {
            var first = item.First().FullName.TrimEnd('/').Split('/');
            var state = first[1];
            var originalName = first[2];
            var targetRoot = state == "enabled" ? enabledRoot : disabledRoot;
            var stagingRoot = state == "enabled" ? enabledStage : disabledStage;
            Directory.CreateDirectory(targetRoot);
            var targetName = UniqueFileName(originalName, targetRoot);
            if (state == "enabled")
            {
                foreach (var record in restoredSettings.TexturePackInstallRecords
                         .Where(record => record is not null && string.Equals(
                             record.InstalledFileName, originalName, StringComparison.OrdinalIgnoreCase)))
                    record.InstalledFileName = targetName;
            }
            var hasChildren = item.Any(entry => entry.FullName.TrimEnd('/').Split('/').Length > 3);
            var isDirectory = hasChildren || item.Any(entry => entry.FullName.EndsWith('/'));
            var stagedPath = Path.Combine(stagingRoot, targetName);
            var destinationPath = Path.Combine(targetRoot, targetName);

            foreach (var entry in item)
            {
                var parts = entry.FullName.TrimEnd('/').Split('/');
                var relativeParts = parts.Skip(3).ToArray();
                if (entry.FullName.EndsWith('/'))
                {
                    var directoryPath = relativeParts.Length == 0
                        ? stagedPath
                        : Path.Combine(new[] { stagedPath }.Concat(relativeParts).ToArray());
                    Directory.CreateDirectory(directoryPath);
                    continue;
                }

                parts = entry.FullName.Split('/');
                relativeParts = parts.Skip(3).ToArray();
                var outputPath = relativeParts.Length == 0
                    ? stagedPath
                    : Path.Combine(new[] { stagedPath }.Concat(relativeParts).ToArray());
                if (relativeParts.Length > 0)
                    Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
                using var input = entry.Open();
                using var output = File.Create(outputPath);
                CopyEntry(entry, input, output);
            }

            if (isDirectory)
                Directory.CreateDirectory(stagedPath);
            results.Add((stagedPath, destinationPath, isDirectory));
        }

        return results;
    }

    private static HashSet<string> GetProfileNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(ModProfileStore.RootDirectory))
            return names;
        foreach (var profileDirectory in Directory.EnumerateDirectories(ModProfileStore.RootDirectory))
        {
            if ((File.GetAttributes(profileDirectory) & FileAttributes.ReparsePoint) != 0)
                continue;
            var manifestPath = Path.Combine(profileDirectory, "profile.json");
            if (!File.Exists(manifestPath))
                continue;
            var manifest = JsonSerializer.Deserialize<ProfileManifest>(File.ReadAllText(manifestPath));
            if (!string.IsNullOrWhiteSpace(manifest?.Name))
                names.Add(manifest.Name);
        }

        return names;
    }

    private static string ValidateProfileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidDataException("A profile name in the backup is invalid.");
        name = name.Trim();
        if (name.Length is 0 or > 50 || name.Any(char.IsControl))
            throw new InvalidDataException("A profile name in the backup is invalid.");
        return name;
    }

    private static string UniqueName(string originalName, HashSet<string> existingNames, int maxLength)
    {
        var name = originalName[..Math.Min(originalName.Length, maxLength)];
        var suffix = " (restored)";
        for (var index = 1; existingNames.Contains(name); index++)
        {
            var numberedSuffix = index == 1 ? suffix : $" (restored {index})";
            name = originalName[..Math.Min(originalName.Length, maxLength - numberedSuffix.Length)] + numberedSuffix;
        }

        return name;
    }

    private static string UniqueFileName(string originalName, string destinationRoot)
    {
        var candidate = originalName;
        var extension = Path.GetExtension(originalName);
        var stem = Path.GetFileNameWithoutExtension(originalName);
        for (var index = 1; File.Exists(Path.Combine(destinationRoot, candidate))
             || Directory.Exists(Path.Combine(destinationRoot, candidate)); index++)
            candidate = $"{stem} (restored {index}){extension}";
        return candidate;
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry, int maximumBytes)
    {
        if (entry.Length > maximumBytes)
            throw new InvalidDataException($"Backup metadata exceeds the {maximumBytes}-byte limit.");
        using var input = entry.Open();
        using var output = new MemoryStream((int)Math.Min(entry.Length, maximumBytes));
        CopyEntry(entry, input, output);
        return output.ToArray();
    }

    private static void CopyEntry(ZipArchiveEntry entry, Stream input, Stream output)
    {
        var buffer = new byte[81920];
        long copied = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (read > entry.Length - copied)
                throw new InvalidDataException($"Backup entry expands beyond its declared size: {entry.FullName}");
            copied += read;
            output.Write(buffer, 0, read);
        }

        if (copied != entry.Length)
            throw new InvalidDataException($"Backup entry size does not match its declaration: {entry.FullName}");
    }

    private static void DeleteStage(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }
}
