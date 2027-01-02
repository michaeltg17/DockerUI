using System.Globalization;
using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>
/// The LAN Scanner dialog (<c>lan-scan-dialog.tsx</c>): the fields of a run, its status line, and the
/// rows of the list it makes.
/// </summary>
/// <remarks>
/// A row is found by the card key it would become (<c>data-card-key</c>), never by its title: two rows can
/// share a name (one host, two services) and the key is what the verbs the dialog calls are addressed by.
/// Nothing here writes a setting: the dialog asks for a run, and only the rows a person selects become
/// cards, through the API.
/// </remarks>
public sealed class LanScanDialog(ILocator root) : DialogObject(root)
{
    public const string Title = "LAN Scanner";

    /// <summary>The subnet an empty field means, stated in the dialog as the placeholder of that field.</summary>
    public const string DefaultSubnet = "192.168.1.0/24";

    /// <summary>The line shown while the fields hold nothing, which says what nothing asks for.</summary>
    public const string EmptyFieldsHint =
        "Leave the subnet empty to scan 192.168.1.0/24, and both port fields to sweep every port.";

    /// <summary>What the dialog answers for a value that is not a network address at all.</summary>
    public const string NotACidrError = $"Use an IPv4 CIDR, e.g. '{DefaultSubnet}'.";

    /// <summary>
    /// What the dialog answers when the address is a real IPv4 one and the prefix is not: a missing
    /// prefix (a host) and a prefix over 32 are the same mistake about the same half of the value.
    /// </summary>
    public const string BadPrefixError = "The prefix length must be between 0 and 32.";

    /// <summary>What the dialog answers for one port field filled while the other is left empty.</summary>
    public const string HalfFilledPortsError =
        "Enter both ports, or leave both fields empty to sweep every port.";

    /// <summary>What the dialog answers for a port range that starts above where it ends.</summary>
    public const string ReversedPortsError = "The first port cannot be above the last.";

    /// <summary>The panel, addressed by its accessible name.</summary>
    public static ILocator Of(IPage page) => PanelOf(page, Title);

    /// <summary>The three fields of a run. They are labelled by their visible text, so they are found by it.</summary>
    public ILocator SubnetField => Root.GetByLabel("Subnet");

    public ILocator PortsFromField => Root.GetByLabel("Ports from");

    public ILocator PortsToField => Root.GetByLabel("Ports to");

    /// <summary>The verb that starts a run. It is disabled while any field is refused.</summary>
    public ILocator StartScanButton => Button("Start scan");

    /// <summary>
    /// The dialog's 'Cancel': it stops the run where it stands, it does not close the dialog. That is why
    /// it is not the ui kit's Cancel, and why leaving the panel is <see cref="DialogObject.CloseButton"/>.
    /// </summary>
    public ILocator CancelScanButton => Button("Cancel");

    /// <summary>The line that says what the scan is doing, and what it ended as.</summary>
    public ILocator Status => Root.GetByRole(AriaRole.Status);

    /// <summary>One endpoint the scan reached, by the key of the card it would become.</summary>
    public ILocator Row(string cardKey) => Root.Locator($"[data-card-key='{cardKey}']");

    /// <summary>A section of the list: its header, which opens it, selects it, and counts it.</summary>
    public ILocator Section(string id) => Root.Locator($"[data-section='{id}']");

    /// <summary>The verb for the rows that are selected, e.g. 'Add 3'.</summary>
    public ILocator AddRowsButton(int count) => Button($"Add {count}");

    /// <summary>The verb for leaving the selected rows off the grid, e.g. 'Hide 3'.</summary>
    public ILocator HideRowsButton(int count) => Button($"Hide {count}");

    /// <summary>
    /// Types the subnet and the port range and starts a run. An empty range leaves both fields alone,
    /// which asks for every port, and an empty subnet is the default one.
    /// </summary>
    public async Task StartScanAsync(string? subnet = null, int? portFrom = null, int? portTo = null)
    {
        if (subnet is not null)
            await SubnetField.FillAsync(subnet);

        if (portFrom is int first)
            await PortsFromField.FillAsync(first.ToString(CultureInfo.InvariantCulture));

        if (portTo is int last)
            await PortsToField.FillAsync(last.ToString(CultureInfo.InvariantCulture));

        await StartScanButton.ClickAsync();
    }

    /// <summary>Stops the running scan where it stands.</summary>
    public Task CancelScanAsync() => CancelScanButton.ClickAsync();

    /// <summary>Clicks a row to select it (the click a person makes, not a check state set from here).</summary>
    public Task SelectRowAsync(string cardKey) => Row(cardKey).ClickAsync();

    /// <summary>Clicks the dialog's 'Add n' verb for the current selection.</summary>
    public Task AddSelectedRowsAsync(int count) => AddRowsButton(count).ClickAsync();

    /// <summary>Clicks the dialog's 'Hide n' verb for the current selection.</summary>
    public Task HideSelectedRowsAsync(int count) => HideRowsButton(count).ClickAsync();

    /// <summary>Opens a section of the list that starts closed, so its rows are on screen.</summary>
    public Task OpenSectionAsync(string id) => Section(id).ClickAsync();

    /// <summary>Waits for the status line to say the run is over.</summary>
    public async Task WaitFinishedAsync(int timeoutMs = AppsPage.StateChangeTimeoutMs) =>
        await Status.GetByText("Scan finished")
            .WaitForAsync(new LocatorWaitForOptions { Timeout = timeoutMs });
}
