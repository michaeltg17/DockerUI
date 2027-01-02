using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>
/// The icon picker (<c>icon-picker-dialog.tsx</c>) - one component, opened from both card forms, so it
/// has one page object: the shortcut form and the edit-app form each reach it through their own
/// <c>OpenIconPickerAsync</c>, and everything below the tile grid is stated once.
/// </summary>
/// <remarks>
/// The picker closes itself when a tile or a state button is chosen, which is why the verbs here wait for
/// this panel to be gone rather than for anything in the form behind it.
/// </remarks>
public sealed class IconPickerDialog(ILocator root) : DialogObject(root)
{
    public const string Title = "Choose an icon";

    const string SearchLabel = "Search icons by name";

    /// <summary>The picker's own panel, addressed by its accessible name.</summary>
    public static ILocator Of(IPage page) => PanelOf(page, Title);

    public ILocator SearchBox => SearchField(SearchLabel);

    /// <summary>The scrollable grid of tiles.</summary>
    public ILocator IconGrid => Root.Locator(".grid.overflow-auto");

    /// <summary>The tile for one icon path, the same path the card ends up showing.</summary>
    public ILocator IconTile(string icon) => IconGrid.Locator($"img[src='{icon}']");

    /// <summary>The first tile of the unfiltered grid, for a test that only wants some real icon.</summary>
    public ILocator FirstIconTile => IconGrid.Locator("img").First;

    /// <summary>
    /// The picker's 'Auto'. In an app form it is the card following what its runtime resolves and is
    /// always clickable; in a shortcut form it applies the suggestion for the typed name and stays
    /// disabled - with a title saying why - until the dashboard has found one.
    /// </summary>
    public ILocator AutoButton => Button("Auto");

    /// <summary>The picker's 'None': the operator's own no icon, which is not the same as following the runtime.</summary>
    public ILocator NoneButton => Button("None");

    /// <summary>Types a search term and leaves the picker open, so a test can read what the grid kept.</summary>
    public Task SearchAsync(string term)
    {
        ArgumentNullException.ThrowIfNull(term);
        return SearchBox.FillAsync(term);
    }

    /// <summary>Searches for an icon by its file name and clicks its tile.</summary>
    public async Task PickBySearchAsync(string icon, int timeoutMs = AppsPage.StateChangeTimeoutMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(icon);

        await SearchBox.FillAsync(Path.GetFileNameWithoutExtension(icon));
        await IconTile(icon).ClickAsync();
        await WaitClosedAsync(timeoutMs);
    }

    /// <summary>
    /// Clicks the first tile and returns its path, so the caller can assert the card shows that icon.
    /// The picker is left as the click left it: a test that wants the form's answer asserts the form.
    /// </summary>
    public async Task<string> PickFirstIconAsync()
    {
        var tile = FirstIconTile;
        var path = await tile.GetAttributeAsync("src");
        await tile.ClickAsync();
        return path ?? string.Empty;
    }

    /// <summary>
    /// Chooses one of the picker's two answers that is not a tile - 'Auto' or 'None'. Both close the
    /// picker and leave the form behind it open.
    /// </summary>
    public async Task ChooseStateAsync(string state)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(state);
        await Button(state).ClickAsync();
    }

    /// <summary>
    /// Whether the picker marks one of its states as this card's current answer. The dialog has to say
    /// which of the three answers a card holds - an auto icon, no icon, a chosen one - and only the
    /// picker shows all three side by side.
    /// </summary>
    public async Task<bool> IsStateMarkedAsync(string state)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(state);

        var pressed = await Button(state).EvaluateAsync<string?>(
            "element => element.getAttribute('aria-pressed')");

        return bool.TryParse(pressed, out var isMarked) && isMarked;
    }

    /// <summary>
    /// Waits until 'Auto' offers the named suggestion, then applies it.
    /// </summary>
    /// <remarks>
    /// The wait is on the button's title rather than on it becoming enabled: while nothing matches the
    /// typed name the button is disabled and its title says so, so the title naming the icon the button
    /// would apply is the first moment the answer is knowable - and the message it never got there names
    /// what the button actually reads.
    /// </remarks>
    public async Task ApplySuggestedIconAsync(string suggestedIconLabel, int timeoutMs = AppsPage.StateChangeTimeoutMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(suggestedIconLabel);

        var auto = AutoButton;
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        string? title;

        while (true)
        {
            title = await auto.GetAttributeAsync("title");

            if (title is not null && title.Contains(suggestedIconLabel, StringComparison.Ordinal) && await auto.IsEnabledAsync())
                break;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"The icon picker never suggested '{suggestedIconLabel}'. Its 'Auto' button reads: {title ?? "no title"}");

            await Task.Delay(250);
        }

        await auto.ClickAsync();
        await WaitClosedAsync(timeoutMs);
    }
}
