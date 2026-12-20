using Api.Settings;
using Api.Setup;

namespace Api.Features.Settings
{
    /// <summary>
    /// The settings endpoint response: the current <see cref="DockerUISettings"/> plus the
    /// dashboard's own compose project (<see cref="Self"/>) and its build version
    /// (<see cref="Version"/>), both derived at build/run time rather than bound from configuration.
    /// </summary>
    internal sealed record SettingsResponse : DockerUISettings
    {
        /// <summary>
        /// The compose project this dashboard runs in, or null when the daemon is unreachable
        /// or the dashboard is not containerized.
        /// </summary>
        public string? Self { get; set; }

        /// <summary>
        /// The version this build was compiled with (<see cref="ProductVersion.Value"/>): the
        /// release version, or the reserved <c>&lt;version&gt;-beta.N</c> of a beta image. It is
        /// shown in the dashboard menu so a person testing a beta pin can confirm what is running
        /// without going to the daemon.
        /// </summary>
        public string Version { get; init; } = ProductVersion.Value;
    }
}
