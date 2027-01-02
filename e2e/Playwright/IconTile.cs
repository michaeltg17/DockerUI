using System.Globalization;
using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>
/// The two reads every icon tile answers, whether it is a card's tile in the grid or the preview tile of
/// a form: the hue it was given, and the colour the browser made of it.
/// </summary>
/// <remarks>
/// A tile says which hue it was given (<c>AppIcon</c>'s <c>data-hue</c>), and a hue is what the API
/// reports and the settings file stores, so that attribute is the one place the three can be compared -
/// without reading a colour back out of the browser's own CSS serialization. The computed style is the
/// only way to ask what the browser made of that hue: two tiles with the same hue must look the same, and
/// a tile that names a hue but renders nothing is a bug this tells you about.
/// </remarks>
static class IconTile
{
    /// <summary>The hue a tile names itself with, or null when it shows an icon image instead of a colour.</summary>
    internal static async Task<int?> HueAsync(ILocator tile)
    {
        ArgumentNullException.ThrowIfNull(tile);

        var hue = await tile.GetAttributeAsync("data-hue");

        return int.TryParse(hue, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    internal static Task<string?> PaintAsync(ILocator tile)
    {
        ArgumentNullException.ThrowIfNull(tile);
        return tile.EvaluateAsync<string?>("element => getComputedStyle(element).backgroundColor");
    }
}
