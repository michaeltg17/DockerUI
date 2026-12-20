namespace Api.Settings
{
    /// <summary>
    /// The dashboard's single-admin authentication: whether it asks for a password at all
    /// (<see cref="Mode"/>) and where the credential comes from - never the credential itself.
    /// The credential is input the deployment supplies through a read-mounted file, because the
    /// only settings file the dashboard has is git-tracked: an inline hash would be a permanent
    /// copy of the credential in git history, and the app must be able to run with a settings
    /// file it never writes. The app never writes either of the two paths either; rotating the
    /// credential means editing that file and restarting.
    /// </summary>
    internal sealed record AuthSettings
    {
        public const int DefaultSessionLifetimeDays = 7;

        /// <summary>The longest session lifetime the dashboard allows.</summary>
        public const int MaximumSessionLifetimeDays = 365;

        public const int DefaultMaxLoginAttemptsPerWindow = 20;

        public const int DefaultLoginRateLimitWindowMinutes = 5;

        /// <summary>
        /// 'Open' or 'Password'. Defaults to <see cref="AuthMode.Password"/>: a forgotten section
        /// must not be an open door. Only the explicit 'Open' unlocks the dashboard, and it must
        /// name no credential (the validator rejects that contradiction).
        /// </summary>
        public AuthMode Mode { get; set; } = AuthMode.Password;

        /// <summary>
        /// Path of a file holding the dashboard password (the form this lab already uses for every
        /// other secret: a bind-mounted or compose-secret file, 0600, never in git). Read once at
        /// boot, verified through a hash derived in memory, and never logged or returned anywhere.
        /// Mutually exclusive with <see cref="AdminPasswordHashFile"/>.
        /// </summary>
        public string? PasswordFile { get; set; }

        /// <summary>
        /// Path of a file holding the password as a PHC string, e.g.
        /// '$argon2id$v=19$m=19456,t=2,p=1$&lt;saltB64&gt;$&lt;hashB64&gt;' (the form a gitops value or a
        /// ConfigMap can carry without a secret store, since a verifier reveals nothing on its own).
        /// Read once at boot. Mutually exclusive with <see cref="PasswordFile"/>.
        /// </summary>
        public string? AdminPasswordHashFile { get; set; }

        /// <summary>
        /// How many days a session issued at sign-in stays valid. Sliding: activity past
        /// half the lifetime extends the expiry by the same span.
        /// </summary>
        public int SessionLifetimeDays { get; set; } = DefaultSessionLifetimeDays;

        /// <summary>Sign-in attempts a client may make per window before the login route answers 429.</summary>
        public int MaxLoginAttemptsPerWindow { get; set; } = DefaultMaxLoginAttemptsPerWindow;

        /// <summary>The window <see cref="MaxLoginAttemptsPerWindow"/> applies to.</summary>
        public int LoginRateLimitWindowMinutes { get; set; } = DefaultLoginRateLimitWindowMinutes;
    }
}
