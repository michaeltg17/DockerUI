using DockerUI.Api.Features.Auth.Models;

namespace DockerUI.Api.Features.Auth.Endpoints
{
    internal sealed record LoginInput(string? Password);

    internal static class LoginEndpoint
    {
        /// <summary>The rate-limiting policy capping sign-in attempts per client.</summary>
        public const string RateLimitPolicy = "login";

        /// <summary>The path under the auth group, named here because the OpenAPI document says which calls answer without a session.</summary>
        public const string Path = "login";

        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapPost(Path, async (
                LoginInput input,
                HttpContext http,
                AuthService authService,
                CredentialProvider credentials) =>
            {
                // Open mode: nothing to verify, and no cookie is issued - there is no credential
                // to tie a session to.
                if (!authService.IsPasswordRequired)
                    return Results.Ok(AuthStatusResponse.From(credentials, showCredential: true));

                if (!authService.VerifyPassword(input.Password))
                    return UnauthorizedResponse.Problem(UnauthorizedResponse.IncorrectPasswordDetail);

                // The session carries the current credential's fingerprint, so it stays valid across
                // restarts and stops being valid when the credential is rotated.
                await authService.SignInAsync(http).ConfigureAwait(false);

                // The caller has just proved the credential, so it may see the same description of it
                // a signed-in '/me' returns: the login page's dashboard is reached with this answer,
                // and the authentication card would otherwise open with an empty path.
                return Results.Ok(AuthStatusResponse.From(credentials, showCredential: true));
            }).AllowAnonymous()
                .RequireRateLimiting(RateLimitPolicy)
                .WithSummary("Exchange the credential for a session")
                .WithDescription("""
                    When the dashboard is configured with no password this answers the same status as GET /me and
                    issues no cookie - there is no credential to tie a session to. Otherwise a correct password
                    starts a cookie session whose lifetime is decided by the settings, and the session stops being
                    valid when the credential behind it is rotated.

                    The credential itself is not this app's to change: it is a read-only file the deployment
                    supplies, so a password change is a file edit plus a restart. This answer says where the
                    credential came from, which is the answer to 'can I change it here?' - no.
                    """)
                .Produces<AuthStatusResponse>(StatusCodes.Status200OK)
                .ProducesProblem(StatusCodes.Status401Unauthorized)
                .ProducesProblem(StatusCodes.Status429TooManyRequests);
        }
    }
}
