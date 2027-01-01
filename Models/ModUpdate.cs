namespace DashDeck.Models;

internal sealed record ModUpdate(string InstalledVersion, GeodeMod Latest)
{
    public string Name => Latest.Name;
    public string Details => $"{Latest.Id}  •  installed {InstalledVersion}  •  latest {Latest.Version}";
}
