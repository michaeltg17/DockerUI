using DockerUI.Api.Settings;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Options;
using System.Security.Claims;

namespace DockerUI.Api.Features.Auth
{
    /// <summary>
    /// The session half of the dashboard's authentication: issuing and checking the single admin's
    /// session cookie. The credential itself is <see cref="CredentialProvider"/>'s (read once at
    /// boot, never writable here) - what this type owns is the claims a signed-in browser carries,
    /// including the credential fingerprint that ties a session to the credential that created it.
    /// The session's lifetime is decided at sign-in from the live settings, so a later edit of
    /// 'SessionLifetimeDays' applies to the next sign-in; the cookie's sliding renewal keeps the
    /// span issued then.
    /// </summary>
    internal sealed class AuthService(CredentialProvider credentials, IOptionsMonitor<DockerUISettings> settings)
    {
        /// <summary>The single implicit user; the dashboard has no usernames.</summary>
        public const string AdminUsername = "admin";

        /// <summary>Whether the dashboard asks for a password at all; in open mode it is public.</summary>
        public bool IsPasswordRequired => credentials.IsPasswordRequired;

        /// <summary>Whether the password is the one the deployment supplied; false in open mode.</summary>
        public bool VerifyPassword(string? password) => credentials.Matches(password);

        /// <summary>
        /// Issues the session cookie. It carries the current credential fingerprint, so a session
        /// outlives a restart but not a rotated credential - see <see cref="CredentialProvider"/>.
        /// </summary>
        public Task SignInAsync(HttpContext http)
        {
            var lifetimeDays = settings.CurrentValue.Auth?.SessionLifetimeDays
                ?? AuthSettings.DefaultSessionLifetimeDays;

            var claims = new List<Claim> { new(ClaimTypes.Name, AdminUsername) };

            if (credentials.Fingerprint is { } fingerprint)
                claims.Add(new Claim(CredentialProvider.FingerprintClaimType, fingerprint));

            var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);

            var properties = new AuthenticationProperties
            {
                ExpiresUtc = DateTimeOffset.UtcNow.AddDays(lifetimeDays),
            };

            return http.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                new ClaimsPrincipal(identity),
                properties);
        }

        /// <summary>
        /// Whether a principal is a session the current credential still stands behind: authenticated,
        /// and issued for the credential that is loaded now. A session whose fingerprint claim was
        /// dropped by a rotation stops counting, which is the sign-out a rotated shared password owes
        /// the people who signed in with the old one.
        /// </summary>
        public bool SessionIsCurrent(ClaimsPrincipal principal) =>
            principal.Identity?.IsAuthenticated == true && credentials.SessionMatchesCredential(principal);
    }
}
