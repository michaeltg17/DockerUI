using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>
/// The shortcut form (<c>shortcut-dialog.tsx</c>) - one component for adding and editing, so one page
/// object for both: the only difference a test should not have to know is the verb it shows, 'Create' for
/// a card being made and 'Save' for a card that exists.
/// </summary>
public sealed class ShortcutDialog(ILocator root, bool isEditing) : CardFormDialog(root)
{
    public const string AddTitle = "Add shortcut";

    /// <summary>The title this form carries: 'Add shortcut', or 'Edit {the name the card already has}'.</summary>
    public static string TitleFor(string? editingName) =>
        editingName is null ? AddTitle : $"Edit {editingName}";

    /// <summary>The form's panel, addressed by that title.</summary>
    public static ILocator Of(IPage page, string? editingName = null) => PanelOf(page, TitleFor(editingName));

    /// <summary>The validation messages this form shows for a value that was typed.</summary>
    public const string MissingNameError = "Enter a name.";

    public const string InvalidUrlError = "Enter a valid URL, e.g. https://example.com or obs://startstream.";

    /// <summary>The verb for a card being made. It is disabled until the form would accept one.</summary>
    public ILocator CreateButton => Button("Create");

    /// <summary>The verb for a card that already exists.</summary>
    public ILocator SaveButton => Button("Save");

    /// <summary>The submit button this form shows, which is the only thing the two modes differ in.</summary>
    public ILocator SubmitButton => isEditing ? SaveButton : CreateButton;

    /// <summary>Types the two values a shortcut needs, leaving the form open for whatever step comes next.</summary>
#pragma warning disable CA1054 // The url is the value typed into the dialog's URL field, not a Uri to use.
    public async Task FillAsync(string name, string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(url);

        await NameField.FillAsync(name);
        await UrlField.FillAsync(url);
    }
#pragma warning restore CA1054

    /// <summary>
    /// Submits the form and waits for it to close, which is what an accepted create or save looks like
    /// from outside: the card is what the form was for, and the form is gone once it has one.
    /// </summary>
    public async Task SubmitAsync(int timeoutMs = AppsPage.StateChangeTimeoutMs)
    {
        await SubmitButton.ClickAsync();
        await WaitClosedAsync(timeoutMs);
    }
}
