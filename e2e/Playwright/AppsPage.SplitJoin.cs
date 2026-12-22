using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>AppsPage part: splitting stack services into their own cards and joining them back.</summary>
public sealed partial class AppsPage
{
    /// <summary>The card menu label for splitting a service out of a stack.</summary>
    public const string SplitLabel = "Split";

    /// <summary>The card menu label for joining a split part back into its stack.</summary>
    public const string JoinLabel = "Join";

    /// <summary>
    /// Splits a service out of a stack via the card menu's Split submenu and waits for the
    /// part's card (titled with the service name) to appear.
    /// </summary>
    public async Task SplitServiceAsync(string stack, string service, int timeoutMs = StateChangeTimeoutMs)
    {
        var menu = await OpenCardMenuAsync(stack);
        var submenu = await OpenGroupSubmenuAsync(menu, SplitLabel);
        await MenuItem(submenu, service).ClickAsync();
        await Card(service).WaitForAsync(new LocatorWaitForOptions { Timeout = timeoutMs, State = WaitForSelectorState.Visible });
    }

    /// <summary>Joins a split part back into its stack via the card menu and waits for the part's card to leave the page.</summary>
    public async Task JoinPartAsync(string part, int timeoutMs = StateChangeTimeoutMs)
    {
        var menu = await OpenCardMenuAsync(part);
        await MenuItem(menu, JoinLabel).ClickAsync();
        await Card(part).WaitForAsync(new LocatorWaitForOptions { Timeout = timeoutMs, State = WaitForSelectorState.Hidden });
    }

    /// <summary>
    /// Waits until an entry of a stack's Split submenu carries the icon that marks an already split
    /// service, or until it carries none. A menu is a view over the app list the page currently holds, so
    /// an entry that has not been re-rendered yet shows the other answer: counting the mark without waiting
    /// for it asserts what the page happened to paint a moment ago.
    /// </summary>
    public static async Task WaitForSplitMarkAsync(ILocator submenu, string service, bool marked, int timeoutMs = StateChangeTimeoutMs)
        => await MenuItem(submenu, service).Locator("svg").WaitForAsync(
            new LocatorWaitForOptions
            {
                Timeout = timeoutMs,
                State = marked ? WaitForSelectorState.Attached : WaitForSelectorState.Detached,
            });
}
