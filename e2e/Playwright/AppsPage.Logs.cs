using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>AppsPage part: the logs dialog and the terminal that renders a log read (#240, #241).</summary>
public sealed partial class AppsPage
{
    /// <summary>How long a log view is given to hold text. The terminal is loaded only while a dialog is open, so an open dialog legitimately has none for a moment.</summary>
    const int LogViewTextTimeoutMs = 20_000;

    /// <summary>A logs dialog, addressed by its accessible name (e.g. 'Docker UI logs' or 'web-stack logs').</summary>
    public ILocator LogsDialog(string title) => Page.GetByRole(AriaRole.Dialog, new PageGetByRoleOptions { Name = title, Exact = true });

    /// <summary>The search field every logs dialog offers (#240).</summary>
    public ILocator LogsSearchBox => Page.GetByRole(AriaRole.Searchbox, new PageGetByRoleOptions { Name = "Search logs", Exact = true });

    /// <summary>How many lines a logs search kept, the answer a term is typed for.</summary>
    public ILocator LogsMatchCount => Page.GetByText(LogsMatchCountPattern());

    /// <summary>The log view of a dialog: a terminal, whose buffer is bottom-pinned, so what it shows is the newest part of the read (#241).</summary>
    public static ILocator LogsTerminal(ILocator dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        return dialog.GetByTestId("logs-terminal");
    }

    /// <summary>The notice a byte-bounded read shows, so a trimmed answer does not read like the whole log.</summary>
    public static ILocator LogsTrimmedNotice(ILocator dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        return dialog.GetByText("Older output was trimmed: this is the newest part of these logs.");
    }

    /// <summary>
    /// Waits for a dialog's log view to hold text - and, when given one, the text it must hold - and
    /// returns what the view shows.
    ///
    /// Reading the view's text rather than matching a locator is what this feature makes necessary:
    /// xterm's DOM renderer puts only the rows of its <b>viewport</b> in the DOM, so a line of a long log
    /// that is not in the viewport is not in the page at all, and a test that waited for such a line would
    /// be asserting a viewport rather than the read. What a search leaves is short, so it is on screen -
    /// which is also what a person typing that term is doing.
    /// </summary>
    public static async Task<string> WaitForLogViewTextAsync(ILocator dialog, string? text = null)
    {
        var terminal = LogsTerminal(dialog);
        await terminal.WaitForAsync(new LocatorWaitForOptions { Timeout = StateChangeTimeoutMs });

        var deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(LogViewTextTimeoutMs);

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
    /// The newest line a log view is showing. A terminal's buffer is bottom-pinned, so that line is on the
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
    private static partial Regex LogsMatchCountPattern();
}
