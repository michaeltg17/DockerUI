using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>
/// The dashboard menu's authentication card (<c>auth-status-dialog.tsx</c>). It is read-only by design:
/// the credential belongs to the deployment, so the card names the file and the restart instead of
/// offering a field - which is what a test of this card asserts in its text.
/// </summary>
public sealed class AuthStatusDialog(ILocator root) : DialogObject(root)
{
    /// <summary>The menu item that opens it.</summary>
    public const string MenuItemLabel = "Authentication";

    public const string Title = MenuItemLabel;

    /// <summary>The panel, addressed by its accessible name.</summary>
    public static ILocator Of(IPage page) => PanelOf(page, Title);
}
