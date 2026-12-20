using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace Api.Features.Health;

internal static class HealthEndpoints
{
    public const string LivePath = "health/live";
    public const string ReadyPath = "health/ready";

    public static void Map(IEndpointRouteBuilder app)
    {
        // Both are anonymous on purpose: the callers are the container's curl healthcheck and the
        // orchestrator's readiness probe, and neither can sign in. A dashboard that asks its people
        // for a password would otherwise be reported unhealthy by its own healthcheck.
        app.MapHealthChecks(LivePath, new HealthCheckOptions
        {
            Predicate = _ => false,
            ResponseWriter = HealthCheckResponseWriter.WriteAsync
        }).AllowAnonymous();

        app.MapHealthChecks(ReadyPath, new HealthCheckOptions
        {
            ResponseWriter = HealthCheckResponseWriter.WriteAsync
        }).AllowAnonymous();
    }
}
