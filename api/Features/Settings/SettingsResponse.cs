using DockerUI.Api.Settings;
using DockerUI.Api.Setup;

namespace DockerUI.Api.Features.Settings
{
    /// <summary>
    /// The settings endpoint response: the current <see cref="DockerUISettings"/> plus the version this
    /// build was compiled with (<see cref="Version"/>), which is derived at build time rather than bound
    /// from configuration.
    /// </summary>
    internal sealed record SettingsResponse : DockerUISettings
    {
        /// <summary>
        /// The version this build was compiled with (<see cref="ProductVersion.Value"/>): the
        /// release version, or the reserved <c>&lt;version&gt;-beta.N</c> of a beta image. It is
        /// shown in the dashboard menu so a person testing a beta pin can confirm what is running
        /// without going to the daemon.
        /// </summary>
        public string Version { get; init; } = ProductVersion.Value;
    }
}
