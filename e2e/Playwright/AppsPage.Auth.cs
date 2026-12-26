using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>
/// AppsPage part: the login page - a page this app shows instead of the grid, so its controls stay with
/// the page - and the two cards that explain the credential. Those cards are
/// <see cref="PasswordSourceDialog"/> and <see cref="AuthStatusDialog"/>.
/// </summary>
public sealed partial class AppsPage
{
    /// <summary>The login page's password field; shown while a password is required and this context holds no valid session.</summary>
    public ILocator LoginPasswordBox => Page.GetByRole(AriaRole.Textbox, new PageGetByRoleOptions { Name = "Password", Exact = true });

    /// <summary>The login page's "What is the password?" button; opens the card explaining where the credential comes from.</summary>
    public ILocator PasswordSourceLink => Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = PasswordSourceDialog.SourceLinkLabel, Exact = true });

    /// <summary>The login page's "Sign in" button.</summary>
    public ILocator LoginButton => Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Sign in", Exact = true });

    /// <summary>The login page's error slot; shows the API's message after a failed sign-in.</summary>
    public ILocator LoginError => Page.GetByRole(AriaRole.Alert);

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
    /// Opens the credential card from the login page: the file the password comes from, because a person
    /// who cannot get in has no way to change it here.
    /// </summary>
    public async Task<PasswordSourceDialog> OpenPasswordSourceDialogAsync(int timeoutMs = StateChangeTimeoutMs)
    {
        await PasswordSourceLink.ClickAsync();

        var dialog = new PasswordSourceDialog(PasswordSourceDialog.Of(Page));
        await dialog.Root.WaitForAsync(new LocatorWaitForOptions { Timeout = timeoutMs });
        return dialog;
    }

    /// <summary>
    /// Opens the authentication card from the dashboard menu. It is read-only by design: the credential
    /// belongs to the deployment, so the card names the file instead of editing it.
    /// </summary>
    public async Task<AuthStatusDialog> OpenAuthenticationDialogAsync(int timeoutMs = StateChangeTimeoutMs)
    {
        var menu = await OpenDashboardMenuAsync();
        await MenuItem(menu, AuthStatusDialog.MenuItemLabel).ClickAsync();

        var dialog = new AuthStatusDialog(AuthStatusDialog.Of(Page));
        await dialog.Root.WaitForAsync(new LocatorWaitForOptions { Timeout = timeoutMs });
        return dialog;
    }
}
