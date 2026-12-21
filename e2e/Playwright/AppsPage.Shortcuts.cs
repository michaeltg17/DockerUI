using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>AppsPage part: shortcuts — create, delete, and their dialogs.</summary>
public sealed partial class AppsPage
{
    /// <summary>A shortcut dialog, addressed by its accessible name ('Add shortcut' or 'Edit {name}').</summary>
    public ILocator ShortcutDialog(string title) => Page.GetByRole(AriaRole.Dialog, new PageGetByRoleOptions { Name = title, Exact = true });

    /// <summary>
    /// Opens the "Add shortcut" dialog, fills in the name and url (and optionally an icon by
    /// value) and submits. The dialog is expected to close once the create call succeeds.
    /// </summary>
#pragma warning disable CA1054 // The url is the value typed into the dialog's URL field, not a Uri to use.
    public async Task CreateShortcutAsync(string name, string url, string? icon = null, int timeoutMs = StateChangeTimeoutMs)
    {
        var dialog = await OpenAddShortcutDialogAsync(name, url, timeoutMs);

        if (icon is not null)
            await PickIconBySearchAsync(dialog, icon, timeoutMs);

        await SubmitShortcutDialogAsync(dialog, timeoutMs);
    }

    /// <summary>
    /// Opens the "Add shortcut" dialog, fills in the name and url, applies the icon the
    /// picker's 'Auto' button suggests for that name, and submits.
    /// </summary>
    public async Task CreateShortcutWithSuggestedIconAsync(
        string name,
        string url,
        string suggestedIconLabel,
        int timeoutMs = StateChangeTimeoutMs)
    {
        var dialog = await OpenAddShortcutDialogAsync(name, url, timeoutMs);

        await ApplySuggestedIconAsync(dialog, suggestedIconLabel, timeoutMs);
        await SubmitShortcutDialogAsync(dialog, timeoutMs);
    }
#pragma warning restore CA1054

    /// <summary>
    /// Opens the "Add shortcut" dialog and fills in the name and url, leaving it open so
    /// callers can take another step (an icon, a color) before submitting.
    /// </summary>
#pragma warning disable CA1054 // As above: the url is text typed into the dialog's URL field.
    public async Task<ILocator> OpenAddShortcutDialogAsync(string name, string url, int timeoutMs = StateChangeTimeoutMs)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(url);

        var menu = await OpenDashboardMenuAsync();
        await MenuItem(menu, "Add shortcut").ClickAsync();

        var dialog = ShortcutDialog("Add shortcut");
        await dialog.WaitForAsync(new LocatorWaitForOptions { Timeout = timeoutMs });

        await dialog.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true }).FillAsync(name);
        await dialog.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "URL", Exact = true }).FillAsync(url);

        return dialog;
    }
#pragma warning restore CA1054

    /// <summary>Opens the dialog's icon picker and clicks the tile whose image is <paramref name="icon"/>.</summary>
    async Task PickIconBySearchAsync(ILocator dialog, string icon, int timeoutMs)
    {
        var picker = await OpenIconPickerAsync(dialog, timeoutMs);

        await picker
            .GetByRole(AriaRole.Searchbox, new LocatorGetByRoleOptions { Name = "Search icons by name", Exact = true })
            .FillAsync(Path.GetFileNameWithoutExtension(icon));
        await picker.Locator(".grid.overflow-auto").Locator($"img[src='{icon}']").ClickAsync();
        await picker.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = timeoutMs });
    }

    /// <summary>
    /// Opens the dialog's icon picker and clicks 'Auto' once it offers the name-based
    /// suggestion. While nothing matches the typed name the button is disabled and its title
    /// says so, so the wait is on the title naming the icon the button would apply.
    /// </summary>
    async Task ApplySuggestedIconAsync(ILocator dialog, string suggestedIconLabel, int timeoutMs)
    {
        var picker = await OpenIconPickerAsync(dialog, timeoutMs);
        var auto = picker.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Auto", Exact = true });

        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        string? title;

        while (true)
        {
            title = await auto.GetAttributeAsync("title");

            if (title is not null && title.Contains(suggestedIconLabel, StringComparison.Ordinal) && await auto.IsEnabledAsync())
                break;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"The icon picker never suggested '{suggestedIconLabel}'. Its 'Auto' button reads: {title ?? "no title"}");

            await Task.Delay(250);
        }

        await auto.ClickAsync();
        await picker.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = timeoutMs });
    }

    /// <summary>Clicks the shortcut dialog's icon button and waits for the picker to open.</summary>
    async Task<ILocator> OpenIconPickerAsync(ILocator dialog, int timeoutMs)
    {
        await dialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Choose icon", Exact = true })
            .ClickAsync();

        var picker = Page.GetByRole(AriaRole.Dialog, new PageGetByRoleOptions { Name = "Choose an icon", Exact = true });
        await picker.WaitForAsync(new LocatorWaitForOptions { Timeout = timeoutMs });
        return picker;
    }

    /// <summary>
    /// Submits the shortcut dialog and waits for it to close (the create succeeded). Public because a
    /// test that takes another step in the dialog - a color, an icon - submits it itself.
    /// </summary>
    public static async Task SubmitShortcutDialogAsync(ILocator dialog, int timeoutMs = StateChangeTimeoutMs)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Create", Exact = true }).ClickAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = timeoutMs });
    }

    /// <summary>A dialog's row of colors: the swatches and, for a card that exists, 'Auto'.</summary>
    static ILocator ColorRow(ILocator dialog) =>
        dialog.GetByRole(AriaRole.Group, new LocatorGetByRoleOptions { Name = "Card color", Exact = true });

    /// <summary>Picks the dialog's swatch for that hue.</summary>
    public static async Task ChooseDialogColorAsync(ILocator dialog, int hue)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        await ColorRow(dialog)
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = $"Color {hue}", Exact = true })
            .ClickAsync();
    }

    /// <summary>Picks the dialog's 'Auto' - no color of its own, the one the dashboard derives.</summary>
    public static async Task ChooseDialogColorAutoAsync(ILocator dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        await ColorRow(dialog)
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Auto", Exact = true })
            .ClickAsync();
    }

    /// <summary>
    /// The color the dialog marks as the card's answer: the hue whose swatch is pressed, or null when
    /// 'Auto' is. Exactly one answer has to be marked, and Playwright's strict mode is what says so -
    /// a dialog that marks two, or none, fails here rather than reading as an answer.
    /// </summary>
    public static async Task<int?> MarkedDialogColorAsync(ILocator dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        // A swatch is named by its hue; 'Auto' is the row's only control that is not.
        var label = await ColorRow(dialog).Locator("[aria-pressed='true']").GetAttributeAsync("aria-label");

        return label is null ? null : HueOfColorLabel(label);
    }

    /// <summary>The dialog's preview tile, while it is a painted tile (its initials tile).</summary>
    static ILocator DialogPreviewTile(ILocator dialog) =>
        dialog.Locator("button[aria-label='Choose icon'] > [data-hue]");

    /// <summary>The color the dialog previews, which is the color the card would get.</summary>
    public static Task<int?> DialogPreviewColorAsync(ILocator dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        return TileHueAsync(DialogPreviewTile(dialog));
    }

    /// <summary>What the dialog's preview tile is painted with, as the browser resolved it.</summary>
    public static Task<string?> DialogPreviewPaintAsync(ILocator dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        return TilePaintAsync(DialogPreviewTile(dialog));
    }

    /// <summary>
    /// The hue a card's tile is painted with, or null when the card shows an icon image instead.
    /// </summary>
    public Task<int?> CardColorAsync(string appName) => TileHueAsync(Card(appName).Locator("[data-hue]").First);

    /// <summary>What a card's tile is painted with, as the browser resolved it.</summary>
    public Task<string?> CardPaintAsync(string appName) => TilePaintAsync(Card(appName).Locator("[data-hue]").First);

    /// <summary>
    /// The hue a tile names itself with. A tile says which hue it was given (AppIcon's data-hue), and a
    /// hue is what the api reports and the settings file stores, so this is the one place they can be
    /// compared - without reading a color back out of the browser's own CSS serialization.
    /// </summary>
    static async Task<int?> TileHueAsync(ILocator tile)
    {
        var hue = await tile.GetAttributeAsync("data-hue");

        return int.TryParse(hue, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    /// <summary>
    /// The color a tile is actually painted with. Read from the computed style, which is the only way to
    /// ask what the browser made of the hue: two tiles with the same hue must look the same, and a tile
    /// that names a hue but renders nothing is a bug this tells you about.
    /// </summary>
    static Task<string?> TilePaintAsync(ILocator tile) =>
        tile.EvaluateAsync<string?>("element => getComputedStyle(element).backgroundColor");

    static int? HueOfColorLabel(string? label)
    {
        var match = label is null ? null : ColorLabelRegex().Match(label);

        return match is { Success: true }
            ? int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)
            : null;
    }

    [GeneratedRegex(@"^Color (\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ColorLabelRegex();

    /// <summary>The delete confirmation dialog, addressed by its accessible name.</summary>
    public ILocator DeleteShortcutDialog => Page.GetByRole(AriaRole.Dialog, new PageGetByRoleOptions { Name = "Delete shortcut", Exact = true });

    /// <summary>Right-clicks a shortcut's card, deletes it, confirms the dialog, then waits for the card to leave the page.</summary>
    public async Task DeleteShortcutAsync(string name, int timeoutMs = StateChangeTimeoutMs)
    {
        var menu = await OpenCardMenuAsync(name);
        await MenuItem(menu, "Delete").ClickAsync();
        await DeleteShortcutDialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Delete", Exact = true })
            .ClickAsync();
        await Card(name).WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = timeoutMs });
    }
}
