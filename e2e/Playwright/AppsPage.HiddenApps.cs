using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>
/// AppsPage part: hiding a card, and opening the list of hidden ones. That list and showing a card again
/// are <see cref="HiddenAppsDialog"/>.
/// </summary>
public sealed partial class AppsPage
{
    /// <summary>Right-clicks the given card and hides it, waiting for it to leave the page.</summary>
    public async Task HideAppAsync(string appName, int timeoutMs = StateChangeTimeoutMs)
    {
        var menu = await OpenCardMenuAsync(appName);
        await MenuItem(menu, "Hide").ClickAsync();
        await Card(appName).WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = timeoutMs });
    }

    /// <summary>Opens the 'View hidden apps' dialog from the dashboard menu and returns it.</summary>
    public async Task<HiddenAppsDialog> OpenHiddenAppsDialogAsync(int timeoutMs = StateChangeTimeoutMs)
    {
        var menu = await OpenDashboardMenuAsync();
        await MenuItem(menu, "View hidden apps").ClickAsync();

        var dialog = new HiddenAppsDialog(HiddenAppsDialog.Of(Page));
        await dialog.Root.WaitForAsync(new LocatorWaitForOptions { Timeout = timeoutMs });
        return dialog;
    }
}
