using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>
/// AppsPage part: opening a logs dialog. The dialog - its search, its terminal, what a read shows - is
/// <see cref="LogsDialog"/>, including why a test reads the view instead of matching a line in it.
/// </summary>
public sealed partial class AppsPage
{
    /// <summary>
    /// Returns the logs dialog with the given title, once it is open. The title is what the panel is
    /// addressed by: a card's logs are '{title} logs', the dashboard's own are 'Docker UI logs'.
    /// </summary>
    public async Task<LogsDialog> OpenLogsDialogAsync(string title, int timeoutMs = StateChangeTimeoutMs)
    {
        var dialog = new LogsDialog(LogsDialog.Of(Page, title));
        await dialog.Root.WaitForAsync(new LocatorWaitForOptions { Timeout = timeoutMs });
        return dialog;
    }
}
