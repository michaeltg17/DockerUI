namespace DockerUI.Api.Settings
{
    /// <summary>
    /// Configuration for the on-demand LAN scan: the subnet to prefill the scanner's dialog with,
    /// how long to wait for a connect, whether mDNS is also browsed, and CIDR ranges to skip.
    /// </summary>
    // CA1056: the subnet and excludes are CIDR strings so a bad value degrades gracefully instead of invalidating settings.
#pragma warning disable CA1056
    internal sealed record LanSettings
    {
        /// <summary>
        /// The CIDR range the scanner's dialog starts with, e.g. '192.168.1.0/24'. What a scan
        /// actually looks at is in the scan request, not here: which subnet and which ports matter
        /// changes between one afternoon and the next, and a list in a settings file is a list that
        /// goes stale. What is scanned is not written back either - this value is the operator's, set
        /// by hand.
        /// </summary>
        public string? Subnet { get; set; }

        /// <summary>How long to wait for a TCP connect before giving up on a host/port.</summary>
        public int ProbeTimeoutMs { get; set; } = 400;

        /// <summary>Whether to also browse mDNS (BONJOUR) services alongside the subnet scan.</summary>
        public bool Mdns { get; set; } = true;

        /// <summary>CIDR ranges to skip during the subnet scan, e.g. the dashboard's own host.</summary>
        public string[]? Excludes { get; set; }
    }
#pragma warning restore CA1056
}
