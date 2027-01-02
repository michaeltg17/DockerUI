namespace DockerUI.Api.Features.Lan.Models
{
    /// <summary>
    /// Where the dashboard's one LAN scan stands. There is only ever one: a second scan is refused
    /// while one runs, and the last finished scan stays readable (with the candidates it found) until
    /// a new one replaces it or the dashboard restarts.
    /// </summary>
    internal enum LanScanStage
    {
        /// <summary>No scan has run since this process started.</summary>
        Idle,

        /// <summary>A scan is running and streaming its findings.</summary>
        Running,

        /// <summary>A scan ran to the end of its subnet and port range.</summary>
        Completed,

        /// <summary>
        /// A scan was cancelled part way through. The endpoints it had already found stay in the
        /// result: cancelling stops the search, it does not throw away what the search saw.
        /// </summary>
        Cancelled,

        /// <summary>
        /// A scan stopped because it could not go on (a subnet that cannot be resolved). Its
        /// <see cref="LanScanSnapshot.Error">reason</see> is what the dialog says.
        /// </summary>
        Failed,
    }
}
