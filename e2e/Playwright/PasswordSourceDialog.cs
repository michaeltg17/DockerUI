using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>
/// The card the login page offers when someone asks "What is the password?"
/// (<c>password-source-dialog.tsx</c>). A person who cannot get in is not offered a reset: the card says
/// the password is the deployment's file, which is the honest answer and the one that leads to the operator.
/// </summary>
public sealed class PasswordSourceDialog(ILocator root) : DialogObject(root)
{
    public const string Title = "The dashboard password";

    /// <summary>The login-page button that opens it.</summary>
    public const string SourceLinkLabel = "What is the password?";

    /// <summary>The credential setting the card names when pointing it at another file.</summary>
    public const string CredentialSettingLabel = "DockerUI:Auth:PasswordHashFile";

    /// <summary>The panel, addressed by its accessible name.</summary>
    public static ILocator Of(IPage page) => PanelOf(page, Title);
}
