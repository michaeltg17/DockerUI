using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>
/// The ui kit's confirmation dialog (<c>confirm-dialog.tsx</c>) - the one surface that asks before a verb
/// removes something. Its title is what it asks about ('Delete shortcut'), and its confirming button is
/// the verb itself, which is why the label is a parameter rather than a name this class invents.
/// </summary>
public sealed class ConfirmDialog(ILocator root) : DialogObject(root)
{
    /// <summary>The panel, addressed by the question it asks.</summary>
    public static ILocator Of(IPage page, string title)
    {
        return PanelOf(page, title);
    }

    /// <summary>Asks for the panel by one of the titles this dashboard draws.</summary>
    public static ILocator DeleteShortcut(IPage page) => Of(page, "Delete shortcut");

    /// <summary>The verb being confirmed - 'Delete', 'Remove' - named by the caller because that is what the dialog shows.</summary>
    public async Task ConfirmAsync(string confirmLabel, int timeoutMs = AppsPage.StateChangeTimeoutMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(confirmLabel);

        await Button(confirmLabel).ClickAsync();
        await WaitClosedAsync(timeoutMs);
    }
}
