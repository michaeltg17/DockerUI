namespace DockerUI.Api.Settings
{
    /// <summary>
    /// Whether the dashboard asks its single admin for a password. This is a setting and never a
    /// consequence of a credential being present: the credential comes from a file the deployment
    /// supplies (see <see cref="AuthSettings.PasswordHashFile"/>), so "a password is configured"
    /// would otherwise mean "that path resolved" - a typo'd path would silently unlock the
    /// dashboard. Reading it once at boot is deliberate: changing it takes a restart, which is also
    /// what rotating the credential file costs, and both are the same operator action.
    /// </summary>
    internal enum AuthMode
    {
        /// <summary>
        /// No password: the dashboard is open to everyone who can reach it. Only this explicit
        /// value unlocks it - a missing or unreadable <c>Auth</c> section never does.
        /// </summary>
        Open,

        /// <summary>
        /// The default. Sign-in requires the password the deployment's hash verifies, and a missing,
        /// unreadable or unparseable credential fails the boot rather than the first login.
        /// </summary>
        Password,
    }
}
