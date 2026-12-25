using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>
/// AppsPage part: opening the card edit dialog. The form - its fields, its icon tile, its colours, and
/// what saving it means - is <see cref="EditAppDialog"/>.
/// </summary>
public sealed partial class AppsPage
{
    /// <summary>
    /// Opens the edit form from the given card's menu and returns it once it is open.
    /// </summary>
    /// <remarks>
    /// Which form a card's 'Edit' opens is the card's own business: a shortcut has
    /// <see cref="OpenAddEditShortcutDialogAsync"/>, a card with a runtime has this one. Both panels carry
    /// the title 'Edit {what the grid shows}', so a caller chooses by the kind of card it right-clicked.
    /// </remarks>
    public async Task<EditAppDialog> OpenEditDialogAsync(string displayName, int timeoutMs = StateChangeTimeoutMs)
    {
        var menu = await OpenCardMenuAsync(displayName);
        await MenuItem(menu, "Edit").ClickAsync();

        var dialog = new EditAppDialog(EditAppDialog.Of(Page, displayName));
        await dialog.Root.WaitForAsync(new LocatorWaitForOptions { Timeout = timeoutMs });
        return dialog;
    }
}
