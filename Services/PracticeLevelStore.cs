using DashDeck.Models;
using System.Text.Json;

namespace DashDeck.Services;

internal sealed class PracticeLevelStore
{
    private const int MaximumLevels = 10_000;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static string StorePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DashDeck", "practice-levels.json");

    public List<PracticeLevel> Load()
    {
        if (!File.Exists(StorePath))
            return [];

        var levels = JsonSerializer.Deserialize<List<PracticeLevel>>(File.ReadAllText(StorePath))
            ?? throw new InvalidDataException($"Practice tracker data is empty: {StorePath}");
        Validate(levels);
        return levels.OrderBy(level => level.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public void Save(IReadOnlyCollection<PracticeLevel> levels)
    {
        Validate(levels);
        Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
        var temporaryPath = $"{StorePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(levels, JsonOptions));
            File.Move(temporaryPath, StorePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static void Validate(IReadOnlyCollection<PracticeLevel> levels)
    {
        if (levels.Count > MaximumLevels)
            throw new InvalidDataException($"Practice tracker exceeds {MaximumLevels} levels.");
        if (levels.Any(level => level is null
                || level.Id == Guid.Empty
                || string.IsNullOrWhiteSpace(level.Name)
                || level.Name.Length > 120
                || level.LevelId is null
                || level.LevelId.Length > 32
                || level.Difficulty is not ("Unrated" or "Auto" or "Easy" or "Normal"
                    or "Hard" or "Harder" or "Insane" or "Easy Demon" or "Medium Demon"
                    or "Hard Demon" or "Insane Demon" or "Extreme Demon")
                || level.BestPercent is < 0 or > 100
                || level.Attempts < 0
                || level.Notes is null
                || level.Notes.Length > 2_000))
            throw new InvalidDataException("Practice tracker data contains invalid level details.");
        if (levels.Select(level => level.Id).Distinct().Count() != levels.Count)
            throw new InvalidDataException("Practice tracker data contains duplicate level IDs.");
    }
}
