using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>AppsPage part: authentication - the login page, and the read-only card describing the credential.</summary>
public sealed partial class AppsPage
{
    /// <summary>The dashboard menu's item that opens the authentication card.</summary>
    public const string AuthenticationLabel = "Authentication";

    /// <summary>The login page's password field; shown while a password is required and this context holds no valid session.</summary>
    public ILocator LoginPasswordBox => Page.GetByRole(AriaRole.Textbox, new PageGetByRoleOptions { Name = "Password", Exact = true });

    /// <summary>The login page's "What is the password?" button; opens the card explaining where the credential comes from.</summary>
    public ILocator PasswordSourceLink => Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "What is the password?", Exact = true });

    /// <summary>The card the login page offers: the credential is the deployment's file, not something to recover.</summary>
    public ILocator PasswordSourceDialog => Page.GetByRole(AriaRole.Dialog, new PageGetByRoleOptions { Name = "The dashboard password", Exact = true });

    /// <summary>The login page's "Sign in" button.</summary>
    public ILocator LoginButton => Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Sign in", Exact = true });

    /// <summary>The login page's error slot; shows the API's message after a failed sign-in.</summary>
    public ILocator LoginError => Page.GetByRole(AriaRole.Alert);

    /// <summary>The dashboard menu's authentication card, addressed by its accessible name.</summary>
    public ILocator AuthStatusDialog => Page.GetByRole(AriaRole.Dialog, new PageGetByRoleOptions { Name = "Authentication", Exact = true });

    /// <summary>Waits until the login page is shown (a password is required and this context holds no valid session).</summary>
    public async Task WaitForLoginPageAsync(int timeoutMs = 30_000)
        => await LoginPasswordBox.WaitForAsync(new LocatorWaitForOptions { Timeout = timeoutMs, State = WaitForSelectorState.Visible });

    /// <summary>Waits until the login page is gone: this context holds a session the dashboard accepts.</summary>
    public async Task WaitForSignedInAsync(int timeoutMs = StateChangeTimeoutMs)
        => await SearchBox.WaitForAsync(new LocatorWaitForOptions { Timeout = timeoutMs, State = WaitForSelectorState.Visible });

    /// <summary>Types the given password on the login page and signs in. A wrong password keeps the form open and shows the API's message.</summary>
    public async Task SubmitLoginAsync(string password)
    {
        await LoginPasswordBox.FillAsync(password);
        await LoginButton.ClickAsync();
    }

    /// <summary>
    /// Opens the authentication card from the dashboard menu. It is read-only by design: the
    /// credential belongs to the deployment, so the card names the file instead of editing it.
    /// </summary>
    public async Task<ILocator> OpenAuthenticationDialogAsync(int timeoutMs = StateChangeTimeoutMs)
    {
        var menu = await OpenDashboardMenuAsync();
        await MenuItem(menu, AuthenticationLabel).ClickAsync();

        var dialog = AuthStatusDialog;
        await dialog.WaitForAsync(new LocatorWaitForOptions { Timeout = timeoutMs });
        return dialog;
    }
}
