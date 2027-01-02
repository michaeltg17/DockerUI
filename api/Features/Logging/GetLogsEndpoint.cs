using DockerUI.Api.Features.Apps.Runtime;
using DockerUI.Api.Setup;

namespace DockerUI.Api.Features.Logging
{
    internal static class GetLogsEndpoint
    {
        public const string Path = "api/logs";

        public static void Map(IEndpointRouteBuilder app)
        {
            app.MapGet(Path, async (IAppRuntime runtime, CancellationToken cancellationToken) =>
            {
                // The runtime's own app is found by the backend itself (own container, or
                // own pod); outside one the logs are simply unavailable, not an error.
                var logs = await runtime.ReadSelfLogsAsync(cancellationToken).ConfigureAwait(false);

                // The same byte bound as an app's logs: the dashboard's own container is the one
                // most likely to have logged a lot, and its log is read the same way (#241).
                var (text, truncated) = LogTail.KeepLatest(logs ?? string.Empty);
                return Results.Ok(new LogDto(logs is not null, text, truncated));
            })
                .WithSummary("A bounded read of the dashboard's own log")
                .WithDescription("""
                    The same byte bound as a card's log, for the same reason: a line has no size. 'available' is
                    false when this process is not running in a container or pod - that is not an error, there is
                    simply no log of its own to read. 'truncated' says older output was dropped.
                    """)
                .Produces<LogDto>(StatusCodes.Status200OK)
                .WithDaemonProblem();
        }
    }

    /// <summary><paramref name="Truncated"/> says the byte bound removed older output; the newest of the dashboard's own log is always there.</summary>
    internal sealed record LogDto(bool Available, string Logs, bool Truncated);
}
