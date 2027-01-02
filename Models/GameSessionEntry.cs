namespace DashDeck.Models;

internal sealed record GameSessionEntry(Guid Id, DateTime StartedAt, DateTime EndedAt)
{
    public TimeSpan Duration => EndedAt > StartedAt ? EndedAt - StartedAt : TimeSpan.Zero;
    public string Details => $"{StartedAt:t} – {EndedAt:t} · {FormatDuration(Duration)}";
    public string DurationText => FormatDuration(Duration);

    private static string FormatDuration(TimeSpan duration) =>
        duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours}:{duration.Minutes:D2}:{duration.Seconds:D2}"
            : $"{duration.Minutes}:{duration.Seconds:D2}";
}
