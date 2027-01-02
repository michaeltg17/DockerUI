using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>
/// The hidden-apps dialog (<c>hidden-apps-dialog.tsx</c>) - the list of cards a person took off the grid,
/// and the one verb it has: show one again.
/// </summary>
/// <remarks>
/// A hidden card is a setting, not a deletion: the card still exists and its settings are kept, which is
/// why the dialog lists it by its title and asks nothing else.
/// </remarks>
public sealed class HiddenAppsDialog(ILocator root) : DialogObject(root)
{
    public const string Title = "Hidden apps";

    /// <summary>The panel, addressed by its accessible name.</summary>
    public static ILocator Of(IPage page) => PanelOf(page, Title);

    /// <summary>The field that narrows the list. Like the grid's search, it never leaves the browser.</summary>
    public ILocator SearchBox => SearchField("Search hidden apps by name");

    /// <summary>The verb of one row: put this card back on the grid.</summary>
    public ILocator ShowButton(string cardTitle) => Button($"Show {cardTitle}");

    /// <summary>Shows one card again. The row is addressed by the title the dialog shows.</summary>
    public Task ShowAppAsync(string cardTitle) => ShowButton(cardTitle).ClickAsync();
}
