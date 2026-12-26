using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>
/// AppsPage part: shortcuts - the entry points for the shortcut form and for deleting a shortcut. The form
/// itself, its fields and its icon and colour choices, are <see cref="ShortcutDialog"/>.
/// </summary>
public sealed partial class AppsPage
{
    /// <summary>
    /// Opens the shortcut form and returns it: the 'Add shortcut' form when no card is named, the form for
    /// a card that exists when one is. Both are the same component, and neither asks a caller which verb it
    /// shows - <see cref="ShortcutDialog.SubmitAsync"/> submits whichever one is there.
    /// </summary>
    public async Task<ShortcutDialog> OpenAddEditShortcutDialogAsync(string? editingName = null, int timeoutMs = StateChangeTimeoutMs)
    {
        if (editingName is null)
        {
            var menu = await OpenDashboardMenuAsync();
            await MenuItem(menu, "Add shortcut").ClickAsync();
        }
        else
        {
            var menu = await OpenCardMenuAsync(editingName);
            await MenuItem(menu, "Edit").ClickAsync();
        }

        var dialog = new ShortcutDialog(ShortcutDialog.Of(Page, editingName), isEditing: editingName is not null);
        await dialog.Root.WaitForAsync(new LocatorWaitForOptions { Timeout = timeoutMs });
        return dialog;
    }

    /// <summary>
    /// Opens the "Add shortcut" form, fills in the name and url (and optionally an icon by value) and
    /// submits. The form closes once the create call succeeds.
    /// </summary>
#pragma warning disable CA1054 // The url is the value typed into the dialog's URL field, not a Uri to use.
    public async Task CreateShortcutAsync(string name, string url, string? icon = null, int timeoutMs = StateChangeTimeoutMs)
    {
        var dialog = await OpenAddEditShortcutDialogAsync(timeoutMs: timeoutMs);
        await dialog.FillAsync(name, url);

        if (icon is not null)
            await (await dialog.OpenIconPickerAsync(timeoutMs)).PickBySearchAsync(icon);

        await dialog.SubmitAsync(timeoutMs);
    }

    /// <summary>
    /// Opens the "Add shortcut" form, fills in the name and url, applies the icon the picker's 'Auto'
    /// button suggests for that name, and submits.
    /// </summary>
    public async Task CreateShortcutWithSuggestedIconAsync(
        string name,
        string url,
        string suggestedIconLabel,
        int timeoutMs = StateChangeTimeoutMs)
    {
        var dialog = await OpenAddEditShortcutDialogAsync(timeoutMs: timeoutMs);
        await dialog.FillAsync(name, url);

        var picker = await dialog.OpenIconPickerAsync(timeoutMs);
        await picker.ApplySuggestedIconAsync(suggestedIconLabel, timeoutMs);

        await dialog.SubmitAsync(timeoutMs);
    }
#pragma warning restore CA1054

    /// <summary>Right-clicks a shortcut's card, deletes it, confirms the dialog, then waits for the card to leave the page.</summary>
    public async Task DeleteShortcutAsync(string name, int timeoutMs = StateChangeTimeoutMs)
    {
        var menu = await OpenCardMenuAsync(name);
        await MenuItem(menu, "Delete").ClickAsync();

        var confirm = new ConfirmDialog(ConfirmDialog.DeleteShortcut(Page));
        await confirm.ConfirmAsync("Delete", timeoutMs);
        await Card(name).WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = timeoutMs });
    }
}
