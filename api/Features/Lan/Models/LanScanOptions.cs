using System.Net;

namespace DockerUI.Api.Features.Lan.Models;

/// <summary>
/// What one LAN scan was asked to look at: a subnet and the ports to sweep on the machines that
/// answer. These belong to the scan, not to the settings file - which ports matter changes between one
/// afternoon and the next, and a list in a config file is a list that goes stale.
/// </summary>
/// <remarks>
/// The port range is the whole range when the request names none: the scan's two passes make that
/// affordable (only the machines that answer are swept), and an endpoint nobody thought to name is
/// exactly the one a discovery scan should find.
/// </remarks>
internal sealed record LanScanOptions(string Subnet, int PortFrom, int PortTo)
{
    /// <summary>The most common home LAN, scanned when the request carries no subnet.</summary>
    public const string DefaultSubnet = "192.168.1.0/24"; // NOSONAR - an example range, not a connection target

    /// <summary>The widest range a scan is asked for: wider than this, the count of addresses stops being a list a person waits for.</summary>
    public const int WidestSubnetPrefix = 8;

    public const int MinPort = 1;
    public const int MaxPort = 65535;

    /// <summary>
    /// The parameters of a scan, as the request states them. Values are refused here rather than at the
    /// first probe, so the answer is about what the person typed instead of about a network they cannot see.
    /// </summary>
    public static LanScanOptions Parse(string? subnet, LanPortRange? ports)
    {
        var requestedSubnet = string.IsNullOrWhiteSpace(subnet) ? DefaultSubnet : subnet.Trim();
        var first = ports?.From ?? MinPort;
        var last = ports?.To ?? MaxPort;

        Validate(requestedSubnet, first, last);

        return new LanScanOptions(requestedSubnet, first, last);
    }

    /// <summary>How many ports one live machine is swept over.</summary>
    public int PortCount => PortTo - PortFrom + 1;

    static void Validate(string subnet, int first, int last)
    {
        if (!IPNetwork.TryParse(subnet, out var network))
            throw new BadHttpRequestException($"The subnet '{subnet}' is not a valid CIDR range, e.g. '{DefaultSubnet}'.");

        // A range is refused before a single probe is made: a /8 is 16M addresses, and the answer to a
        // request for that is a person waiting an hour for a list they did not mean to ask for.
        if (network.PrefixLength < WidestSubnetPrefix)
            throw new BadHttpRequestException($"The subnet '{subnet}' is wider than /{WidestSubnetPrefix}; name a smaller range.");

        if (first is < MinPort or > MaxPort)
            throw new BadHttpRequestException($"The first port of a scan must be between {MinPort} and {MaxPort}.");

        if (last is < MinPort or > MaxPort)
            throw new BadHttpRequestException($"The last port of a scan must be between {MinPort} and {MaxPort}.");

        if (first > last)
            throw new BadHttpRequestException("The first port of a scan cannot be above its last.");
    }
}

/// <summary>
/// The ports of a scan as the request states them. Absent means every port: the dialog writes what the
/// operator typed, and an operator who leaves both fields empty wants the whole range.
/// </summary>
internal sealed record LanPortRange(int From, int To);
