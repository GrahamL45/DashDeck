namespace DashDeck.Models;

internal sealed class PracticeLevel
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string LevelId { get; set; } = "";
    public string Difficulty { get; set; } = "Unrated";
    public int BestPercent { get; set; }
    public int Attempts { get; set; }
    public string Notes { get; set; } = "";
    public DateTime AddedAt { get; set; } = DateTime.Now;
    public DateTime? LastPracticedAt { get; set; }
    public bool IsCompleted { get; set; }
    public string Details =>
        $"{(string.IsNullOrWhiteSpace(LevelId) ? "No level ID" : $"ID {LevelId}")} · {Difficulty} · "
        + $"{BestPercent}% best · {Attempts} attempts"
        + (IsCompleted ? " · COMPLETED" : "");
}
