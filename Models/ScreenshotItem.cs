using System.Windows.Media.Imaging;

namespace DashDeck.Models;

internal sealed record ScreenshotItem(
    string Name,
    string FullPath,
    string Format,
    DateTime Modified,
    BitmapSource? Thumbnail,
    string? PreviewError)
{
    public string Details => $"{Format} · {Modified:g}";
}
