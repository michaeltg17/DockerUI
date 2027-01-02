using DockerUI.Api.Settings;
using Microsoft.Extensions.Options;

namespace DockerUI.Api.Features.Settings
{
    internal static class GetSettingsEndpoint
    {
        public const string Path = "api/settings";

        public static void Map(IEndpointRouteBuilder app)
        {
            app.MapGet(Path, (IOptionsMonitor<DockerUISettings> settings) =>
            {
                var current = settings.CurrentValue;

                return Results.Ok(new SettingsResponse
                {
                    DockerSocketPath = current.DockerSocketPath,
                    PollIntervalSeconds = current.PollIntervalSeconds,
                    BaseUrl = current.BaseUrl,
                    Icons = current.Icons,
                    Apps = current.Apps,
                    Shortcuts = current.Shortcuts,
                    Order = current.Order,
                    Lan = current.Lan,
                });
            })
                .WithSummary("What this dashboard is configured to do, and which build it is")
                .WithDescription("The settings a person owns, in the shape they can write them by hand, plus the " +
                    "version of the running build. The credential is never here: a password belongs to the " +
                    "deployment, not to this file.")
                .Produces<SettingsResponse>(StatusCodes.Status200OK);
        }
    }
}
