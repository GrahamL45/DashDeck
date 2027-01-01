using System.IO.Compression;
using DashDeck.Models;

namespace DashDeck.Services;

internal sealed class TexturePackBackupService
{
    private const int MaxEntries = 20_000;
    private const long MaxArchiveBytes = 2L * 1024 * 1024 * 1024;
    private const long MaxExpandedBytes = 4L * 1024 * 1024 * 1024;

    public void Export(IEnumerable<ManagedItem> packs, string archivePath)
    {
        var selected = packs.ToArray();
        if (selected.Length == 0)
            throw new ArgumentException("Select at least one texture pack to back up.", nameof(packs));

        var fullArchivePath = Path.GetFullPath(archivePath);
        var archiveDirectory = Path.GetDirectoryName(fullArchivePath)
            ?? throw new ArgumentException("The backup path has no parent directory.", nameof(archivePath));
        Directory.CreateDirectory(archiveDirectory);
        var temporaryPath = Path.Combine(archiveDirectory, $".dashdeck-backup-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var archive = ZipFile.Open(temporaryPath, ZipArchiveMode.Create))
            {
                long expandedBytes = 0;
                void AddFile(string path, string entryName)
                {
                    var length = new FileInfo(path).Length;
                    expandedBytes += length;
                    if (expandedBytes > MaxExpandedBytes)
                        throw new InvalidDataException("The selected texture packs exceed the 4 GB backup limit.");
                    if (archive.Entries.Count >= MaxEntries)
                        throw new InvalidDataException("The selected texture packs exceed the 20,000-entry backup limit.");
                    archive.CreateEntryFromFile(path, entryName, CompressionLevel.Optimal);
                }

                foreach (var pack in selected)
                {
                    if (pack.IsDirectory)
                    {
                        var attributes = File.GetAttributes(pack.FullPath);
                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                            throw new InvalidDataException($"Linked texture pack folders cannot be backed up: {pack.Name}");

                        if (archive.Entries.Count >= MaxEntries)
                            throw new InvalidDataException("The selected texture packs exceed the 20,000-entry backup limit.");
                        archive.CreateEntry($"Packs/{pack.Name}/");
                        foreach (var directory in Directory.EnumerateDirectories(
                            pack.FullPath, "*", SearchOption.AllDirectories))
                        {
                            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                                continue;
                            var relative = Path.GetRelativePath(pack.FullPath, directory).Replace('\\', '/');
                            if (archive.Entries.Count >= MaxEntries)
                                throw new InvalidDataException("The selected texture packs exceed the 20,000-entry backup limit.");
                            archive.CreateEntry($"Packs/{pack.Name}/{relative}/");
                        }

                        foreach (var file in Directory.EnumerateFiles(
                            pack.FullPath, "*", SearchOption.AllDirectories))
                        {
                            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                                continue;
                            var relative = Path.GetRelativePath(pack.FullPath, file).Replace('\\', '/');
                            AddFile(file, $"Packs/{pack.Name}/{relative}");
                        }
                    }
                    else
                    {
                        if (!Path.GetExtension(pack.Name).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException($"Unsupported texture pack file: {pack.Name}");
                        AddFile(pack.FullPath, $"Packs/{pack.Name}");
                    }
                }
            }

            if (new FileInfo(temporaryPath).Length > MaxArchiveBytes)
                throw new InvalidDataException("The compressed texture pack backup exceeds the 2 GB limit.");
            File.Move(temporaryPath, fullArchivePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    public int Import(string archivePath, string destinationDirectory)
    {
        var archiveInfo = new FileInfo(archivePath);
        if (!archiveInfo.Exists)
            throw new FileNotFoundException("The selected texture pack backup does not exist.", archivePath);
        if (archiveInfo.Length > MaxArchiveBytes)
            throw new InvalidDataException("Texture pack backups must be 2 GB or smaller.");

        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count is 0 or > MaxEntries)
            throw new InvalidDataException("The backup has an invalid number of entries.");

        var entries = new List<(ZipArchiveEntry Entry, string[] Segments)>();
        var topLevelItems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long expandedBytes = 0;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName;
            if (name.EndsWith("/", StringComparison.Ordinal))
                name = name[..^1];
            var segments = name.Split('/');
            if (segments.Length < 2 || segments[0] != "Packs"
                || segments.Any(segment => segment.Length == 0 || segment is "." or ".."
                    || segment.Contains('\\') || segment.Contains(':'))
                || Path.IsPathRooted(name)
                || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Unsafe or unexpected path in backup: {entry.FullName}");

            var isDirectory = entry.FullName.EndsWith("/", StringComparison.Ordinal);
            if (!isDirectory && segments.Length == 2
                && !Path.GetExtension(segments[1]).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Unexpected file in backup: {entry.FullName}");

            if (!isDirectory)
            {
                if (!seenPaths.Add(name))
                    throw new InvalidDataException($"Duplicate path in backup: {entry.FullName}");
                if (entry.Length > 1024L * 1024 * 1024)
                    throw new InvalidDataException($"A texture pack file exceeds the 1 GB limit: {entry.FullName}");
                expandedBytes += entry.Length;
                if (expandedBytes > MaxExpandedBytes)
                    throw new InvalidDataException("The expanded backup exceeds the 4 GB limit.");
            }

            topLevelItems.Add(segments[1]);
            entries.Add((entry, segments));
        }

        if (topLevelItems.Count == 0)
            throw new InvalidDataException("The backup does not contain any texture packs.");

        Directory.CreateDirectory(destinationDirectory);
        foreach (var item in topLevelItems)
        {
            var target = Path.Combine(destinationDirectory, item);
            if (File.Exists(target) || Directory.Exists(target))
                throw new IOException($"A texture pack named \"{item}\" already exists.");
        }

        var stagingDirectory = Path.Combine(
            destinationDirectory, $".dashdeck-import-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDirectory);
        var movedItems = new List<string>();
        try
        {
            foreach (var (entry, segments) in entries)
            {
                var target = Path.Combine(stagingDirectory, Path.Combine(segments.Skip(1).ToArray()));
                if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(target);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var input = entry.Open();
                using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                input.CopyTo(output);
            }

            foreach (var item in topLevelItems)
            {
                var stagedItem = Path.Combine(stagingDirectory, item);
                var finalItem = Path.Combine(destinationDirectory, item);
                if (Directory.Exists(stagedItem))
                    Directory.Move(stagedItem, finalItem);
                else if (File.Exists(stagedItem))
                    File.Move(stagedItem, finalItem);
                else
                    throw new InvalidDataException($"The backup is missing pack data for \"{item}\".");
                movedItems.Add(finalItem);
            }

            return topLevelItems.Count;
        }
        catch
        {
            foreach (var movedItem in movedItems)
            {
                if (Directory.Exists(movedItem))
                    Directory.Delete(movedItem, recursive: true);
                else if (File.Exists(movedItem))
                    File.Delete(movedItem);
            }
            throw;
        }
        finally
        {
            if (Directory.Exists(stagingDirectory))
                Directory.Delete(stagingDirectory, recursive: true);
        }
    }
}
