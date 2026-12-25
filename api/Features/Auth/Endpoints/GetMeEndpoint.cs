using DockerUI.Api.Features.Auth.Models;

namespace DockerUI.Api.Features.Auth.Endpoints
{
    internal static class GetMeEndpoint
    {
        /// <summary>The path under the auth group, named here because the OpenAPI document says which calls answer without a session.</summary>
        public const string Path = "me";

        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapGet(Path, (HttpContext http, AuthService authService, CredentialProvider credentials) =>
            {
                // While a password is required, only a current session may query it; in open mode the
                // answer is public, which is how the SPA learns it does not need a sign-in at all.
                // A signed-in caller also gets where the credential came from: that is the answer to
                // "can I change this here?" (no - it belongs to the deployment), and the path plus the
                // work factor are all the status reveals.
                return authService.IsPasswordRequired && !authService.SessionIsCurrent(http.User)
                    ? UnauthorizedResponse.Problem(UnauthorizedResponse.NotSignedInDetail)
                    : Results.Ok(AuthStatusResponse.From(credentials, showCredential: true));
            }).AllowAnonymous()
                .WithSummary("Whether a sign-in is needed, and what the credential is")
                .WithDescription("""
                    Answered without a session so a page can ask it before signing in: that is how the dashboard
                    knows it does not need a login at all. While a password is required, the description of the
                    credential - where the file lives, how the hash was made - is only for a current session.
                    """)
                .Produces<AuthStatusResponse>(StatusCodes.Status200OK)
                .ProducesProblem(StatusCodes.Status401Unauthorized);
        }
    }
}
