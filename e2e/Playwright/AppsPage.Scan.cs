using Microsoft.Playwright;
using System.Globalization;

namespace E2E.Playwright;

/// <summary>
/// AppsPage part: the LAN Scanner dialog - its controls, its status line, and the rows of the list a
/// scan makes.
/// </summary>
/// <remarks>
/// A row is found by the card key it would become (<c>data-card-key</c>), never by its title: two rows
/// can share a name (one host, two services) and the key is what the verbs the dialog calls are
/// addressed by.
/// </remarks>
public sealed partial class AppsPage
{
    public ILocator LanScanDialog =>
        Page.GetByRole(AriaRole.Dialog, new PageGetByRoleOptions { Name = "LAN Scanner", Exact = true });

    /// <summary>The line that says what the scan is doing, and what it ended as.</summary>
    public ILocator LanScanStatus => LanScanDialog.GetByRole(AriaRole.Status);

    /// <summary>One endpoint the scan reached, by the key of the card it would become.</summary>
    public ILocator LanScanRow(string cardKey) =>
        LanScanDialog.Locator($"[data-card-key='{cardKey}']");

    /// <summary>A section of the list: its header, which opens it, selects it, and counts it.</summary>
    public ILocator LanScanSection(string id) =>
        LanScanDialog.Locator($"[data-section='{id}']");

    /// <summary>Opens the dashboard menu and clicks 'LAN Scanner'.</summary>
    public async Task OpenLanScannerAsync()
    {
        var menu = await OpenDashboardMenuAsync();
        await MenuItem(menu, "LAN Scanner").ClickAsync();
        await LanScanDialog.WaitForAsync();
    }

    /// <summary>
    /// Types the subnet and the port range into the dialog and starts a scan. An empty range leaves both
    /// fields alone, which asks for every port.
    /// </summary>
    public async Task StartScanInDialogAsync(string subnet, int? portFrom = null, int? portTo = null)
    {
        await LanScanDialog.GetByLabel("Subnet").FillAsync(subnet);

        if (portFrom is int first)
            await LanScanDialog.GetByLabel("Ports from").FillAsync(first.ToString(CultureInfo.InvariantCulture));

        if (portTo is int last)
            await LanScanDialog.GetByLabel("Ports to").FillAsync(last.ToString(CultureInfo.InvariantCulture));

        await LanScanDialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Start scan", Exact = true })
            .ClickAsync();
    }

    /// <summary>Stops the running scan from the dialog.</summary>
    public async Task CancelScanInDialogAsync() =>
        await LanScanDialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Cancel", Exact = true })
            .ClickAsync();

    /// <summary>Clicks a row to select it (the click a person makes, not a check state set from here).</summary>
    public async Task SelectScanRowAsync(string cardKey) =>
        await LanScanRow(cardKey).ClickAsync();

    /// <summary>Clicks the dialog's 'Add n' verb for the current selection.</summary>
    public async Task AddSelectedRowsAsync(int count) =>
        await LanScanDialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = $"Add {count}", Exact = true })
            .ClickAsync();

    /// <summary>Clicks the dialog's 'Hide n' verb for the current selection.</summary>
    public async Task HideSelectedRowsAsync(int count) =>
        await LanScanDialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = $"Hide {count}", Exact = true })
            .ClickAsync();

    /// <summary>Opens a section of the list that starts closed, so its rows are on screen.</summary>
    public async Task OpenScanSectionAsync(string id) =>
        await LanScanSection(id).ClickAsync();

    /// <summary>Waits for the dialog's status line to say the scan is over.</summary>
    public async Task WaitForScanToFinishAsync() =>
        await LanScanStatus
            .GetByText("Scan finished")
            .WaitForAsync(new LocatorWaitForOptions { Timeout = StateChangeTimeoutMs });

    /// <summary>
    /// Opens a discovered card's menu and clicks 'Rescan', which asks the dashboard to read that one
    /// endpoint again. The card is named by what the grid shows, because that is how a person finds it.
    /// </summary>
    public async Task RescanLanAsync(string appName)
    {
        var menu = await OpenCardMenuAsync(appName);
        await MenuItem(menu, "Rescan").ClickAsync();
    }
}
