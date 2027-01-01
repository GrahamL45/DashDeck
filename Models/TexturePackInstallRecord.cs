namespace DashDeck.Models;

internal sealed class TexturePackInstallRecord
{
    public string PageUrl { get; set; } = "";
    public string InstalledFileName { get; set; } = "";
    public DateTime InstalledModifiedUtc { get; set; }
}
