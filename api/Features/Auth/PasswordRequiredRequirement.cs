using Microsoft.AspNetCore.Authorization;

namespace DockerUI.Api.Features.Auth
{
    /// <summary>
    /// Requires a signed-in browser when the dashboard's auth mode is 'Password', and accepts any
    /// request when it is 'Open'. Keeping it a requirement rather than a policy built at startup is
    /// what lets one fallback policy cover both modes.
    /// </summary>
    internal sealed class PasswordRequiredRequirement : IAuthorizationRequirement
    {
    }

    internal sealed class PasswordRequiredHandler(AuthService authService) : IAuthorizationHandler
    {
        public Task HandleAsync(AuthorizationHandlerContext context)
        {
            // Open mode passes everything. Password mode needs a session that the *current*
            // credential still stands behind, so a session issued before a credential rotation is
            // not accepted: the requirement fails and the request answers with a 401 problem, and
            // the SPA shows the login page again. (Refusing an *authenticated* principal makes the
            // cookie handler want to redirect it to an access-denied page; the cookie wiring in
            // Program suppresses that, because a fetch client would follow it into the SPA document.)
            foreach (var requirement in context.Requirements.OfType<PasswordRequiredRequirement>())
            {
                if (!authService.IsPasswordRequired || authService.SessionIsCurrent(context.User))
                    context.Succeed(requirement);
            }

            return Task.CompletedTask;
        }
    }
}
