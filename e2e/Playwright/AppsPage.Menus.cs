using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>AppsPage part: the dashboard and card context menus.</summary>
public sealed partial class AppsPage
{
    /// <summary>The dashboard-wide context menu, open or not.</summary>
    public ILocator DashboardMenu =>
        Page.GetByRole(AriaRole.Menu, new PageGetByRoleOptions { Name = "Dashboard actions", Exact = true });

    /// <summary>A card's context menu, open or not.</summary>
    public ILocator CardMenu(string appName) =>
        Page.GetByRole(AriaRole.Menu, new PageGetByRoleOptions { Name = $"Actions for {appName}", Exact = true });

    /// <summary>
    /// Right-clicks the given app's card and returns the context menu. The card is first scrolled
    /// to the top of the apps panel: the menu closes on any panel scroll, so the right-click must
    /// not have to scroll the card into view, and while the panel is scrolled a reflow can fire a
    /// scroll event that closes the menu before an item is clicked.
    /// </summary>
    public async Task<ILocator> OpenCardMenuAsync(string appName)
    {
        await Card(appName).EvaluateAsync("element => element.scrollIntoView({ block: 'start' });");
        await Card(appName).ClickAsync(new LocatorClickOptions { Button = MouseButton.Right });
        return CardMenu(appName);
    }

    /// <summary>
    /// Right-clicks an empty spot in the page's main area (its padding, never a card) and returns the
    /// dashboard-wide context menu. The spot is below the pinned top bar: the bar is inside that area
    /// and answers a right-click for itself (#285), so the point a person means for the dashboard is
    /// the panel under it.
    /// </summary>
    public async Task<ILocator> OpenDashboardMenuAsync()
    {
        var box = await Main.BoundingBoxAsync()
            ?? throw new InvalidOperationException("The dashboard's main area has no bounding box.");
        var bar = await Header.BoundingBoxAsync()
            ?? throw new InvalidOperationException("The dashboard's top bar has no bounding box.");

        await Page.Mouse.ClickAsync(box.X + 8, bar.Y + bar.Height + 8, new MouseClickOptions { Button = MouseButton.Right });
        return DashboardMenu;
    }

    /// <summary>Hovers a grouped item of a context menu, opening its submenu of options.</summary>
    public async Task<ILocator> OpenGroupSubmenuAsync(ILocator menu, string groupLabel)
    {
        ArgumentNullException.ThrowIfNull(menu);
        ArgumentNullException.ThrowIfNull(groupLabel);

        await MenuItem(menu, groupLabel).HoverAsync();

        var submenu = Page.GetByRole(AriaRole.Menu, new PageGetByRoleOptions { Name = groupLabel, Exact = true });
        await submenu.WaitForAsync(new LocatorWaitForOptions { Timeout = StateChangeTimeoutMs });
        return submenu;
    }

    /// <summary>
    /// Closes an open context menu the way Escape does. A menu left open is not only untidy: it is
    /// positioned over the card it was opened from, so the next right-click is answered by the menu and
    /// never reaches that card.
    /// </summary>
    public async Task CloseMenuAsync(ILocator menu)
    {
        ArgumentNullException.ThrowIfNull(menu);

        await Page.Keyboard.PressAsync("Escape");
        await menu.WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Detached, Timeout = StateChangeTimeoutMs });
    }

    /// <summary>
    /// How far an item's label text starts from its menu's left edge, in page pixels: what that menu
    /// reserves in front of a label. Two items of the same list measure the same distance when their
    /// labels line up, and a list that draws icons (or a check) in front of its rows measures an
    /// icon's width more than one that draws nothing there.
    /// </summary>
    /// <remarks>
    /// The label is the item's last <c>span</c>. A row's only other span is the leading column, and a
    /// row that opens a submenu ends with an svg chevron, not a span - so the last span is the label
    /// whether or not the column is drawn.
    /// </remarks>
    public static async Task<double> LabelInsetAsync(ILocator menu, string itemLabel)
    {
        ArgumentNullException.ThrowIfNull(menu);

        var item = MenuItem(menu, itemLabel);
        await item.WaitForAsync(new LocatorWaitForOptions { Timeout = StateChangeTimeoutMs });

        var label = await item.Locator("span").Last.BoundingBoxAsync()
            ?? throw new InvalidOperationException($"The menu item '{itemLabel}' has no label to measure.");
        var box = await menu.BoundingBoxAsync()
            ?? throw new InvalidOperationException("The menu has no bounding box to measure against.");

        return label.X - box.X;
    }
}
