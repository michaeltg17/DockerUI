using Api.Features.Auth.Models;

namespace Api.Features.Auth.Endpoints
{
    internal static class GetMeEndpoint
    {
        const string Path = "me";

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
            }).AllowAnonymous();
        }
    }
}
