using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>
/// The card-colour control (<c>hue-picker.tsx</c>) - one component, used by both card forms, so one page
/// object reaches it from either. It is a control, not a dialog: it is scoped to the form that draws it.
/// </summary>
public sealed partial class HuePicker(ILocator formRoot)
{
    /// <summary>The group the swatches and 'Auto' belong to.</summary>
    public ILocator Group { get; } = (formRoot ?? throw new ArgumentNullException(nameof(formRoot)))
        .GetByRole(AriaRole.Group, new LocatorGetByRoleOptions { Name = "Card color", Exact = true });

    /// <summary>The swatch for one hue.</summary>
    public ILocator Swatch(int hue) => Group.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = $"Color {hue}", Exact = true });

    /// <summary>'Auto': no colour of its own, the one the dashboard derives from the card's key.</summary>
    public ILocator AutoButton => Group.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Auto", Exact = true });

    /// <summary>Picks the swatch for that hue.</summary>
    public Task ChooseAsync(int hue) => Swatch(hue).ClickAsync();

    /// <summary>Picks 'Auto', which takes the card's own colour back.</summary>
    public Task ChooseAutoAsync() => AutoButton.ClickAsync();

    /// <summary>
    /// The colour the form marks as the card's answer: the hue whose swatch is pressed, or null when
    /// 'Auto' is. Exactly one answer has to be marked, and Playwright's strict mode is what says so - a
    /// form that marks two, or none, fails here rather than reading as an answer.
    /// </summary>
    public async Task<int?> MarkedHueAsync()
    {
        // A swatch is named by its hue; 'Auto' is the group's only control that is not.
        var label = await Group.Locator("[aria-pressed='true']").GetAttributeAsync("aria-label");

        return HueOfColorLabel(label);
    }

    static int? HueOfColorLabel(string? label)
    {
        var match = label is null ? null : ColorLabelRegex().Match(label);

        return match is { Success: true }
            ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)
            : null;
    }

    [GeneratedRegex(@"^Color (\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ColorLabelRegex();
}
