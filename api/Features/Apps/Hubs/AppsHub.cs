using Microsoft.AspNetCore.SignalR;

namespace DockerUI.Api.Features.Apps.Hubs
{
    /// <summary>Pushes app state updates to all connected clients.</summary>
    internal sealed class AppAppsHub : Hub
    {
        /// <summary>The name of the hub event that carries the fresh app list.</summary>
        public const string AppsUpdatedEvent = "appsUpdated";

        /// <summary>
        /// The name of the hub event that carries the LAN scanner's progress and findings. A scan is
        /// minutes of work, so its list is filled as it goes rather than at the end.
        /// </summary>
        public const string LanScanUpdatedEvent = "lanScanUpdated";
    }
}
