using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>
/// AppsPage part: opening the LAN Scanner dialog, and the card verb that asks for one endpoint again. The
/// dialog itself - its fields, its status line, its rows - is <see cref="LanScanDialog"/>.
/// </summary>
public sealed partial class AppsPage
{
    /// <summary>Opens the dashboard's LAN Scanner and returns its dialog once it is open.</summary>
    public async Task<LanScanDialog> OpenLanScannerAsync(int timeoutMs = StateChangeTimeoutMs)
    {
        var menu = await OpenDashboardMenuAsync();
        await MenuItem(menu, "LAN Scanner").ClickAsync();

        var dialog = new LanScanDialog(LanScanDialog.Of(Page));
        await dialog.Root.WaitForAsync(new LocatorWaitForOptions { Timeout = timeoutMs });
        return dialog;
    }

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
