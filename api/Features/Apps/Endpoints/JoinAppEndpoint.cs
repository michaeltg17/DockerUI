using DockerUI.Api.Domain;
using DockerUI.Api.Exceptions;
using DockerUI.Api.Features.Apps.Background;
using DockerUI.Api.Features.Apps.Hubs;
using DockerUI.Api.Features.Settings;
using DockerUI.Api.Setup;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace DockerUI.Api.Features.Apps.Endpoints
{
    /// <summary>
    /// POST /api/apps/join?app=&lt;part key&gt; — joins a split part ('Docker:project:service')
    /// back into its stack: the service is removed from 'DockerUI:AppSplits' and the change is
    /// broadcast to the UI. Joining also works for stale parts whose containers no longer exist.
    /// </summary>
    internal static class JoinAppEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapPost("/join", async (
                [FromQuery] string app,
                AppService appService,
                SettingsStore settingsStore,
                IHubContext<AppAppsHub> hubContext,
                IAppStateMonitor monitor,
                CancellationToken cancellationToken) =>
            {
                AppKeyValidator.Validate(app);

                var settings = settingsStore.Current;

                if (AppCatalog.TryResolveSplitPart(app, settings) is not { } part)
                {
                    // Not a known part: 404 when no app has the key at all, 409 when the app
                    // exists but is not a split part (standalone container or whole stack).
                    var exists = await appService.TryResolveAppAsync(app, cancellationToken).ConfigureAwait(false);

                    throw exists
                        ? new ConflictException($"The app '{app}' is not a split part and cannot be joined.")
                        : new AppNotFoundException(app);
                }

                var stackKey = AppKey.DockerProject(part.Project);
                var current = AppCatalog.GetConfiguredSplitServices(settings, stackKey);
                var joined = current
                    .Where(service => !string.Equals(service, part.Service, StringComparison.Ordinal))
                    .ToList();

                settingsStore.SaveAppSplits(stackKey, joined);
                await AppsEndpointsBroadcast.BroadcastAsync(appService, hubContext, monitor, cancellationToken).ConfigureAwait(false);
                return Results.NoContent();
            })
                .WithSummary("Bring a split part back into its stack")
                .WithDescription("Works for a part whose containers are gone too - a card a split left behind is " +
                    "still a card worth joining back.")
                .Produces(StatusCodes.Status204NoContent)
                .WithCardVerbProblems();
        }
    }
}
