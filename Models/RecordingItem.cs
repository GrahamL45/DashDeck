namespace DashDeck.Models;

internal sealed record RecordingItem(
    string Name,
    string FullPath,
    DateTime Modified,
    long SizeBytes)
{
    public string Details => $"{Modified:g} · {FormatSize(SizeBytes)}";

    private static string FormatSize(long sizeBytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var size = (double)sizeBytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return $"{size:0.##} {units[unit]}";
    }
}
