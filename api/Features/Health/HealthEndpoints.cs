using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace DockerUI.Api.Features.Health;

internal static class HealthEndpoints
{
    public const string LivePath = "health/live";
    public const string ReadyPath = "health/ready";

    public static void Map(IEndpointRouteBuilder app)
    {
        // Both are anonymous on purpose: the callers are the container's curl healthcheck and the
        // orchestrator's readiness probe, and neither can sign in. A dashboard that asks its people
        // for a password would otherwise be reported unhealthy by its own healthcheck.
        // Both are anonymous on purpose: the callers are the container's curl healthcheck and the
        // orchestrator's readiness probe, and neither can sign in. A dashboard that asks its people
        // for a password would otherwise be reported unhealthy by its own healthcheck.
        //
        // They are also the only API surface outside the OpenAPI document (OpenApiConfigurator): a health
        // probe is not a resource a client calls, and the document's info block says which calls answer
        // without a session, these included. '/live' asks nothing of any dependency - a dashboard whose
        // daemon went away is still running - and '/ready' asks the runtime whether it can be reached,
        // answering an RFC 9457 problem with a 503 when it cannot.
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
