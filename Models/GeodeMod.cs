namespace DashDeck.Models;

internal sealed class GeodeMod
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string Version { get; init; }
    public required string GeodeVersion { get; init; }
    public required string GameVersion { get; init; }
    public required long DownloadCount { get; init; }
    public required Uri DownloadUrl { get; init; }
    public required string Sha256 { get; init; }
    public bool IsInstalled { get; set; }
    public string InstallLabel => IsInstalled ? "Installed" : "Install";
    public bool CanInstall => !IsInstalled;
    public string Details => $"{Id}  •  v{Version}  •  Geode {GeodeVersion}  •  GD {GameVersion}  •  {DownloadCount:N0} downloads";
}
