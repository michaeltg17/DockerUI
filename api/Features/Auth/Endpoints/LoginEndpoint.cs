using Api.Features.Auth.Models;

namespace Api.Features.Auth.Endpoints
{
    internal sealed record LoginInput(string? Password);

    internal static class LoginEndpoint
    {
        /// <summary>The rate-limiting policy capping sign-in attempts per client.</summary>
        public const string RateLimitPolicy = "login";

        const string Path = "login";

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
                .RequireRateLimiting(RateLimitPolicy);
        }
    }
}
