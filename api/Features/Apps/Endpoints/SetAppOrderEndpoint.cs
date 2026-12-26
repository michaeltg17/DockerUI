using DockerUI.Api.Features.Apps.Background;
using DockerUI.Api.Features.Apps.Hubs;
using DockerUI.Api.Features.Settings;
using DockerUI.Api.Setup;
using Microsoft.AspNetCore.SignalR;

namespace DockerUI.Api.Features.Apps.Endpoints
{
    /// <summary>The custom card order: the card keys, in the order the user arranged them.</summary>
    internal sealed record AppOrder(IReadOnlyCollection<string> Order);

    internal static class SetAppOrderEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapPut("/order", async (
                AppOrder input,
                SettingsStore settingsStore,
                AppService appService,
                IHubContext<AppAppsHub> hubContext,
                IAppStateMonitor monitor,
                CancellationToken cancellationToken) =>
            {
                var order = (input.Order ?? [])
                    .Select(key => key?.Trim() ?? string.Empty)
                    .Where(key => key.Length > 0)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                settingsStore.SaveAppOrder(order);

                await AppsEndpointsBroadcast.BroadcastAsync(appService, hubContext, monitor, cancellationToken).ConfigureAwait(false);
                return Results.NoContent();
            })
                .WithSummary("Put the cards in the order a person chose")
                .WithDescription("The whole order, as card keys: a key left out is not pinned, and an empty list " +
                    "means no order at all. Order is intent, so it is stored whether or not the card is present now.")
                .Produces(StatusCodes.Status204NoContent)
                .ProducesProblem(StatusCodes.Status400BadRequest)
                .WithDaemonProblem();
        }
    }
}
