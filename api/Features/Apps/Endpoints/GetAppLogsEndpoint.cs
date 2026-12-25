using System.Text;
using DockerUI.Api.Features.Apps.Models;
using DockerUI.Api.Features.Apps.Runtime;
using DockerUI.Api.Setup;
using Microsoft.AspNetCore.Mvc;

namespace DockerUI.Api.Features.Apps.Endpoints
{
    /// <summary>GET /api/apps/logs?app=&lt;key&gt;</summary>
    internal static class GetAppLogsEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapGet("/logs", async (
                [FromQuery] string app,
                IAppRuntime runtime,
                AppService appService,
                CancellationToken cancellationToken) =>
            {
                AppKeyValidator.Validate(app);
                var targets = await appService.ResolveAppUnitsAsync(app, cancellationToken).ConfigureAwait(false);
                var outputs = await runtime.ReadLogsAsync(targets, cancellationToken).ConfigureAwait(false);
                var logs = new StringBuilder();
                var hasLogs = false;
                var truncated = false;

                foreach (var (unit, raw) in outputs)
                {
                    if (string.IsNullOrWhiteSpace(raw))
                    {
                        continue;
                    }

                    // A byte bound per unit, keeping that unit's newest output, so one unit that
                    // redraws one status line cannot push every other unit out of the answer (#241).
                    var (output, unitTruncated) = LogTail.KeepLatest(raw);
                    truncated |= unitTruncated;
                    hasLogs = true;

                    // The dialog title already names a single-unit app, so only
                    // multi-unit apps need a section header per unit.
                    if (outputs.Count > 1)
                    {
                        logs.AppendLine("=== " + unit.Name + " ===");
                    }

                    logs.Append(output).AppendLine();
                }

                // With no log content at all the dialog shows its empty state instead of
                // bare (multi-unit) section headers.
                return Results.Ok(new AppLogsDto(hasLogs ? logs.ToString().TrimEnd() : string.Empty, truncated));
            })
                .WithSummary("A bounded read of a card's own log text")
                .WithDescription("The newest bytes of the output, not its last N lines: a line has no size, " +
                    "and a container that redraws one status line would make 'the last 500 lines' one line of " +
                    "megabytes. 'truncated' says whether older bytes were dropped. Search and filtering belong " +
                    "to the reader, not to this read.")
                .Produces<AppLogsDto>(StatusCodes.Status200OK)
                .WithCardVerbProblems();
        }
    }
}
