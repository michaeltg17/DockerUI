using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>
/// Base for the page object of one dialog: the Playwright component-object pattern. The class wraps the
/// dialog's root locator, every locator it owns is public so a test can assert on it directly, and a
/// method is for the steps that are more than one click (opening the picker and waiting for its answer,
/// submitting and waiting for the panel to go away).
/// </summary>
/// <remarks>
/// One class per dialog because the UI is one component per dialog - <c>shortcut-dialog.tsx</c> is what
/// <see cref="ShortcutDialog"/> addresses, so a change to that form has one place in the suite to follow.
/// The entry point that <i>opens</i> a dialog stays on <see cref="AppsPage"/>, because opening it is a
/// click on the page (a menu item, a card action), not something the dialog does.
/// </remarks>
public abstract class DialogObject(ILocator root)
{
    /// <summary>The dialog panel, the root every locator here is scoped to.</summary>
    public ILocator Root { get; } = root ?? throw new ArgumentNullException(nameof(root));

    /// <summary>
    /// The panel of a dialog, addressed by its accessible name. Every dialog this dashboard draws titles
    /// itself, and the ui kit makes that title the panel's accessible name, so this is the one way the
    /// suite addresses a dialog - never a class or structure the design is free to change.
    /// </summary>
    protected static ILocator PanelOf(IPage page, string title)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        return page.GetByRole(AriaRole.Dialog, new PageGetByRoleOptions { Name = title, Exact = true });
    }

    /// <summary>A control of this dialog, by its accessible name.</summary>
    public ILocator Button(string label) =>
        Root.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = label, Exact = true });

    /// <summary>A text field of this dialog, by the label the form gives it.</summary>
    public ILocator TextField(string label) =>
        Root.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = label, Exact = true });

    /// <summary>A search field of this dialog, by its label.</summary>
    public ILocator SearchField(string label) =>
        Root.GetByRole(AriaRole.Searchbox, new LocatorGetByRoleOptions { Name = label, Exact = true });

    /// <summary>
    /// A validation message the dialog shows for a value that was typed. Exact on purpose: the message is
    /// the answer, and a test that matched part of it would keep passing when the wording changed.
    /// </summary>
    public ILocator FieldError(string message) =>
        Root.GetByText(message, new LocatorGetByTextOptions { Exact = true });

    /// <summary>What the dialog says, as a person reads it.</summary>
    public Task<string> TextAsync() => Root.InnerTextAsync();

    /// <summary>The shared 'Cancel' of the ui kit's dialogs: nothing typed here survives it.</summary>
    public ILocator CancelButton => Button("Cancel");

    /// <summary>Cancels this dialog.</summary>
    public Task CancelAsync() => CancelButton.ClickAsync();

    /// <summary>
    /// The header's close control, which every dialog of the ui kit draws. It is not 'Cancel': a dialog
    /// whose verb already ran (a scan that was started, a log that was read) still leaves through here.
    /// </summary>
    public ILocator CloseButton => Button("Close");

    /// <summary>Waits for the panel to close - which is what an accepted submit looks like from outside.</summary>
    public Task WaitClosedAsync(int timeoutMs = AppsPage.StateChangeTimeoutMs) =>
        Root.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = timeoutMs });

    /// <summary>Closes the panel through its header control and waits for it to be gone.</summary>
    public async Task CloseAsync(int timeoutMs = AppsPage.StateChangeTimeoutMs)
    {
        await CloseButton.ClickAsync();
        await WaitClosedAsync(timeoutMs);
    }
}
