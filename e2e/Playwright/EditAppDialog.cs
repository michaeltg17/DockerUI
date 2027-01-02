using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>
/// The form for an app card - its title, its url, its icon and its colour (<c>edit-app-dialog.tsx</c>).
/// </summary>
/// <remarks>
/// The form prefills from what the operator set, never from what the card resolved: a form that started
/// from resolved values would turn a plain Save into an override nobody chose, and "take it back" would
/// have nothing to mean.
/// </remarks>
public sealed class EditAppDialog(ILocator root) : CardFormDialog(root)
{
    /// <summary>The title this form carries: 'Edit {the title the card shows}'.</summary>
    public static string TitleFor(string displayName) =>
        string.IsNullOrWhiteSpace(displayName) ? throw new ArgumentException("A card title is required.", nameof(displayName)) : $"Edit {displayName}";

    /// <summary>The form's panel, addressed by that title.</summary>
    public static ILocator Of(IPage page, string displayName) => PanelOf(page, TitleFor(displayName));

    /// <summary>The form's verb.</summary>
    public ILocator SaveButton => Button("Save");

    /// <summary>Saves the form and waits for it to close.</summary>
    public async Task SaveAsync(int timeoutMs = AppsPage.StateChangeTimeoutMs)
    {
        await SaveButton.ClickAsync();
        await WaitClosedAsync(timeoutMs);
    }

    /// <summary>
    /// Opens the picker, chooses the first tile it offers and returns that icon's path, so the caller can
    /// assert the card uses it afterwards.
    /// </summary>
    public async Task<string> PickFirstIconAsync()
    {
        var picker = await OpenIconPickerAsync();
        return await picker.PickFirstIconAsync();
    }

    /// <summary>
    /// Chooses one of the picker's answers that is not an icon: 'Auto' (no override - the card takes the
    /// icon its runtime resolves) or 'None' (the operator's own no icon). Both close the picker and leave
    /// this form open, because the choice only exists once it is saved.
    /// </summary>
    public async Task ChooseIconStateAsync(string state)
    {
        var picker = await OpenIconPickerAsync();
        await picker.ChooseStateAsync(state);
    }
}
