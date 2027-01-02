using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>
/// The logs dialog (<c>logs-dialog.tsx</c>) and the terminal that renders a read into it
/// (<c>log-terminal.tsx</c>).
/// </summary>
/// <remarks>
/// The terminal, not a <c>&lt;pre&gt;</c>, is the renderer of record here: a program that redraws one status
/// line has no lines to count, which is why the read is bounded by bytes and why this class reads the
/// <b>view</b> rather than matching a locator. xterm's DOM renderer puts only the rows of its viewport in
/// the DOM, so a line of a long log that is not in the viewport is not in the page at all - a test that
/// waited for such a line would be asserting a viewport rather than the read.
/// </remarks>
public sealed partial class LogsDialog(ILocator root) : DialogObject(root)
{
    /// <summary>How long a log view is given to hold text. The terminal is loaded only while a dialog is open, so an open dialog legitimately has none for a moment.</summary>
    const int ViewTextTimeoutMs = 20_000;

    /// <summary>The panel, addressed by the title it carries: a card's logs are '{title} logs'.</summary>
    public static ILocator Of(IPage page, string title) => PanelOf(page, title);

    /// <summary>The search field every logs dialog offers (#240). The term never leaves the browser.</summary>
    public ILocator SearchBox => SearchField("Search logs");

    /// <summary>The dialog's own log read, asked again without closing the panel.</summary>
    public ILocator RefreshButton => Button("Refresh");

    /// <summary>The log view: a terminal whose buffer is bottom-pinned, so what it shows is the newest part of the read (#241).</summary>
    public ILocator Terminal => Root.GetByTestId("logs-terminal");

    /// <summary>The notice a byte-bounded read shows, so a trimmed answer does not read like the whole log.</summary>
    public ILocator TrimmedNotice =>
        Root.GetByText("Older output was trimmed: this is the newest part of these logs.");

    /// <summary>How many lines a search kept, the answer a term is typed for.</summary>
    public ILocator MatchCount => Root.GetByText(MatchCountPattern());

    /// <summary>The line a search shows when nothing in the read matches the term.</summary>
    public ILocator NoMatchesMessage => Root.GetByText("No matching lines", new LocatorGetByTextOptions { Exact = true });

    /// <summary>
    /// The empty answer of a search: it names the term it did not find and says how to get the read back,
    /// rather than showing an empty panel that reads like the logs went away.
    /// </summary>
    public ILocator NoLineContainsMessage(string term)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(term);
        return Root.GetByText($"No line contains \u201C{term}\u201D");
    }

    /// <summary>The state of a read that holds nothing at all.</summary>
    public ILocator EmptyLogsMessage => Root.GetByText("No logs yet.", new LocatorGetByTextOptions { Exact = true });

    /// <summary>Types a search term into the view.</summary>
    public Task SearchAsync(string term) => SearchBox.FillAsync(term);

    /// <summary>
    /// Waits for the view to hold text - and, when given one, the text it must hold - and returns what it
    /// shows. See the remarks on this class for why the view is read rather than searched.
    /// </summary>
    public async Task<string> WaitForViewTextAsync(string? text = null)
    {
        var terminal = Terminal;
        await terminal.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        var deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(ViewTextTimeoutMs);

        while (true)
        {
            var shown = await terminal.InnerTextAsync();
            if (shown.Trim().Length > 0 && (text is null || shown.Contains(text, StringComparison.Ordinal)))
                return shown;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException(
                    text is null
                        ? "The log view never showed anything."
                        : $"The log view never showed '{text}'. It showed: {Truncate(shown)}");

            await Task.Delay(100);
        }
    }

    /// <summary>
    /// The newest line the view is showing. A terminal's buffer is bottom-pinned, so that line is on the
    /// screen before and after anything else the dialog does - which makes it the line to look for when a
    /// test needs to know the read it started with is still the read on the screen.
    /// </summary>
    public static string NewestShownLine(string shown)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shown);

        var lines = shown.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).ToList();
        return lines.Count > 0 ? lines[^1] : string.Empty;
    }

    static string Truncate(string value) => value[..Math.Min(200, value.Length)];

    [GeneratedRegex(@"\d+ of \d+ lines")]
    private static partial Regex MatchCountPattern();
}
