using DashDeck.Models;
using System.Text.Json;

namespace DashDeck.Services;

internal sealed class GameSessionStore
{
    private const int MaximumSessions = 100_000;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static string StorePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DashDeck", "game-sessions.json");

    public List<GameSessionEntry> Load()
    {
        if (!File.Exists(StorePath))
            return [];

        var sessions = JsonSerializer.Deserialize<List<GameSessionEntry>>(
            File.ReadAllText(StorePath))
            ?? throw new InvalidDataException($"Game session history is empty: {StorePath}");
        Validate(sessions);
        return sessions.OrderByDescending(session => session.StartedAt).ToList();
    }

    public void Save(IReadOnlyCollection<GameSessionEntry> sessions)
    {
        Validate(sessions);
        Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
        var temporaryPath = $"{StorePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(sessions, JsonOptions));
            File.Move(temporaryPath, StorePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static void Validate(IReadOnlyCollection<GameSessionEntry> sessions)
    {
        if (sessions.Count > MaximumSessions)
            throw new InvalidDataException($"Game session history exceeds {MaximumSessions} entries.");
        if (sessions.Any(session => session is null
                || session.Id == Guid.Empty
                || session.EndedAt < session.StartedAt
                || session.EndedAt > DateTime.Now.AddDays(1)))
            throw new InvalidDataException("Game session history contains invalid timestamps or IDs.");
        if (sessions.Select(session => session.Id).Distinct().Count() != sessions.Count)
            throw new InvalidDataException("Game session history contains duplicate IDs.");
    }
}
