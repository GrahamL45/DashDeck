namespace DashDeck.Models;

internal sealed class ManagedItem
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public required bool IsDirectory { get; init; }
    public bool IsEnabled { get; init; } = true;
    public bool IsCatalogTracked { get; init; }
    public string SourcePageUrl { get; init; } = "";
    public DateTime? SourceModifiedUtc { get; init; }
    public string Kind => IsDirectory ? "FOLDER" : Path.GetExtension(Name).TrimStart('.').ToUpperInvariant();
    public string StatusText =>
        $"{Kind} • {(IsEnabled ? "enabled" : "disabled")}"
        + (IsCatalogTracked ? " • catalog tracked" : "");
    public string PackStateText => IsEnabled ? "ENABLED" : "DISABLED";
}
