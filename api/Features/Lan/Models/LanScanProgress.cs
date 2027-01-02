namespace DockerUI.Api.Features.Lan.Models
{
    /// <summary>
    /// How far a running scan has come. Reported as the scan goes so the dialog can say what it is
    /// doing: the two passes of a scan (who is home, then their ports) take very different times, and a
    /// wide subnet is minutes of counting rather than seconds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The counts are what the scan actually did, not an estimate: a scan that is cancelled part way
    /// through leaves the numbers where it stopped, which is what makes a stopped scan's result readable
    /// instead of suspicious.
    /// </para>
    /// <para>
    /// A /16 across every port is four billion probes, so the probe counts are 64-bit while the address
    /// counts are not: the widest subnet this build will sweep has 65,534 addresses, and anything that
    /// counts one per address fits.
    /// </para>
    /// </remarks>
    internal sealed record LanScanProgress
    {
        /// <summary>Which pass is running. A scan that stops between passes still says which one it stopped in.</summary>
        public required LanScanPhase Phase { get; init; }

        /// <summary>Every address in the subnet that was considered, whether it was skipped or probed.</summary>
        public required int HostsTotal { get; init; }

        /// <summary>Addresses left out on purpose: the dashboard's own, or a range the settings exclude.</summary>
        public required int HostsSkipped { get; init; }

        /// <summary>Addresses answered the liveness pass. Ports are swept for these and only these.</summary>
        public int HostsAlive { get; init; }

        /// <summary>Addresses the liveness pass has reached so far, then, in the second pass, the addresses being swept.</summary>
        public int HostsChecked { get; init; }

        /// <summary>(host, port) endpoints probed so far. Zero until the port pass starts, because how many there will be is only known once the live hosts are.</summary>
        public long ProbesCompleted { get; init; }

        /// <summary>(host, port) endpoints this scan will probe: the live hosts crossed with the ports, so unknown until the liveness pass is over.</summary>
        public long ProbesTotal { get; init; }

        /// <summary>Endpoints open so far: the rows the scan has found, web or not.</summary>
        public int EndpointsFound { get; init; }
    }

    /// <summary>Which pass of a scan is running.</summary>
    internal enum LanScanPhase
    {
        /// <summary>Asking every address in the subnet whether it is there.</summary>
        Liveness,

        /// <summary>Sweeping the ports of the addresses that answered.</summary>
        Ports,
    }
}
