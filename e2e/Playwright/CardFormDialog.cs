using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>
/// What the two card forms share - and they share it because the UI does: both ask for a name, a url, an
/// icon and a colour, and both reach the icon picker through the same 'Choose icon' tile
/// (<c>shortcut-dialog.tsx</c> and <c>edit-app-dialog.tsx</c>, <c>icon-picker-dialog.tsx</c>,
/// <c>hue-picker.tsx</c>).
/// </summary>
/// <remarks>
/// What a form does with those four values - Create, Save, and which of its fields the runtime answers by
/// itself - belongs to the form's own class, not here.
/// </remarks>
public abstract class CardFormDialog(ILocator root) : DialogObject(root)
{
    /// <summary>The card's title, as the form would override it.</summary>
    public ILocator NameField => TextField("Name");

    /// <summary>The url the card opens, as the form would override it.</summary>
    public ILocator UrlField => TextField("URL");

    /// <summary>The tile that opens the icon picker, and previews the card's icon and colour.</summary>
    public ILocator ChooseIconButton => Button("Choose icon");

    /// <summary>The form's colour choice: the swatches, and 'Auto'.</summary>
    public HuePicker HuePicker { get; } = new(root);

    /// <summary>The preview tile, while it is a painted tile (its initials tile).</summary>
    public ILocator PreviewTile => Root.Locator("button[aria-label='Choose icon'] > [data-hue]");

    /// <summary>The preview tile while it shows an icon image instead of a colour.</summary>
    public ILocator PreviewImage(string icon)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(icon);
        return Root.Locator($"button[aria-label='Choose icon'] img[src='{icon}']");
    }

    /// <summary>The colour the form previews, which is the colour the card would get.</summary>
    public Task<int?> PreviewColorAsync() => IconTile.HueAsync(PreviewTile);

    /// <summary>What the preview tile is painted with, as the browser resolved it.</summary>
    public Task<string?> PreviewPaintAsync() => IconTile.PaintAsync(PreviewTile);

    /// <summary>Clicks the form's icon tile and returns the picker it opens.</summary>
    public async Task<IconPickerDialog> OpenIconPickerAsync(int timeoutMs = AppsPage.StateChangeTimeoutMs)
    {
        await ChooseIconButton.ClickAsync();

        var picker = new IconPickerDialog(IconPickerDialog.Of(Root.Page));
        await picker.Root.WaitForAsync(new LocatorWaitForOptions { Timeout = timeoutMs });
        return picker;
    }
}
