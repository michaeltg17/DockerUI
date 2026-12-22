using Api.Features.Apps.Runtime;

namespace Api.Features.Logging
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
            });
        }
    }

    /// <summary><paramref name="Truncated"/> says the byte bound removed older output; the newest of the dashboard's own log is always there.</summary>
    internal sealed record LogDto(bool Available, string Logs, bool Truncated);
}
