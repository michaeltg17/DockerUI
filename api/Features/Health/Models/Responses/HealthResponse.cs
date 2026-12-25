using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace DockerUI.Api.Features.Health.Models.Responses;

internal sealed record HealthResponse(HealthStatus Status);
