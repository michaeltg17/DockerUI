using Api.Exceptions;
using Api.Features.Apps;
using Api.Settings;
using Microsoft.Extensions.Options;

namespace Api.Features.Settings
{
    internal static class GetSettingsEndpoint
    {
        public const string Path = "api/settings";

        public static void Map(IEndpointRouteBuilder app)
        {
            app.MapGet(Path, async (AppService appService, IOptionsMonitor<DockerUISettings> settings, CancellationToken cancellationToken) =>
            {
                // The runtime may be unreachable; the rest of the settings must still be served.
                string? self = null;

                try
                {
                    self = await appService.GetSelfAppAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (DockerUIException)
                {
                }

                var current = settings.CurrentValue;

                return Results.Ok(new SettingsResponse
                {
                    Self = self,
                    DockerSocketPath = current.DockerSocketPath,
                    PollIntervalSeconds = current.PollIntervalSeconds,
                    Name = current.Name,
                    BaseUrl = current.BaseUrl,
                    Icons = current.Icons,
                    Apps = current.Apps,
                    Shortcuts = current.Shortcuts,
                    Order = current.Order,
                    Lan = current.Lan,
                });
            })
                .WithSummary("What this dashboard is configured to do, and which build it is")
                .WithDescription("The settings a person owns, in the shape they can write them by hand, plus " +
                    "'self' - the card key of the dashboard's own card, when it runs in a container - and the " +
                    "version of the running build. The credential is never here: a password belongs to the " +
                    "deployment, not to this file.")
                .Produces<SettingsResponse>(StatusCodes.Status200OK);
        }
    }
}
