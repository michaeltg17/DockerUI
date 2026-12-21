using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>AppsPage part: the card edit dialog (name, icon, url, color).</summary>
public sealed partial class AppsPage
{
    /// <summary>The app edit dialog, addressed by its accessible name ('Edit {name}').</summary>
    public ILocator EditAppDialog(string name) => Page.GetByRole(AriaRole.Dialog, new PageGetByRoleOptions { Name = $"Edit {name}", Exact = true });

    /// <summary>Opens the app edit dialog from the given app's card menu and waits for it.</summary>
    public async Task OpenEditDialogAsync(string displayName, int timeoutMs = StateChangeTimeoutMs)
    {
        var menu = await OpenCardMenuAsync(displayName);
        await MenuItem(menu, "Edit").ClickAsync();
        await EditAppDialog(displayName).WaitForAsync(new LocatorWaitForOptions { Timeout = timeoutMs });
    }

    /// <summary>The icon picker an edit dialog opened (it is portaled to the page body).</summary>
    public ILocator IconPicker() =>
        Page.GetByRole(AriaRole.Dialog, new PageGetByRoleOptions { Name = "Choose an icon", Exact = true });

    /// <summary>
    /// Opens the icon picker inside the edit dialog, selects the first available icon,
    /// and returns its path so the caller can assert the card uses it afterwards.
    /// </summary>
    public async Task<string> PickFirstIconAsync(ILocator dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Choose icon", Exact = true }).ClickAsync();
        var picker = IconPicker();
        await picker.WaitForAsync();

        var firstIcon = picker.Locator(".grid.overflow-auto").Locator("img").Nth(0);
        var src = await firstIcon.GetAttributeAsync("src");
        await firstIcon.ClickAsync();
        return src ?? string.Empty;
    }

    /// <summary>
    /// Chooses one of the picker's answers that is not an icon from an open edit dialog: 'Auto'
    /// (no override — the card takes the icon its runtime resolves) or 'None' (an explicit no icon).
    /// Both close the picker and leave the edit dialog open.
    /// </summary>
    public async Task ChooseIconStateAsync(ILocator editDialog, string state)
    {
        ArgumentNullException.ThrowIfNull(editDialog);
        ArgumentException.ThrowIfNullOrWhiteSpace(state);

        await editDialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Choose icon", Exact = true })
            .ClickAsync();
        await IconPicker()
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = state, Exact = true })
            .ClickAsync();
    }

    /// <summary>
    /// Whether the picker marks one of its two icon states as the card's current one. The dialog has
    /// to say which of the three answers a card holds — an auto icon, no icon, a chosen icon — and
    /// only the picker shows all three side by side.
    /// </summary>
    public static async Task<bool> MarksIconStateAsync(ILocator picker, string state)
    {
        ArgumentNullException.ThrowIfNull(picker);

        var button = picker.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = state, Exact = true });
        var pressed = await button.EvaluateAsync<string?>("element => element.getAttribute('aria-pressed')");

        return bool.TryParse(pressed, out var isMarked) && isMarked;
    }

    /// <summary>Saves the edit dialog and waits for it to close.</summary>
    public static async Task SaveEditAsync(ILocator dialog, int timeoutMs = StateChangeTimeoutMs)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Save", Exact = true }).ClickAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = timeoutMs });
    }
}
