using Api.Settings;

namespace Api.Features.Auth.Models
{
    /// <summary>
    /// What the auth endpoints report about the dashboard's authentication: the mode and, for a
    /// signed-in caller, where the credential comes from and what verifying a password costs. Never
    /// the credential itself - the password and its hash are input the deployment supplies, so the
    /// most a client can be told is that they exist and how they are checked.
    /// </summary>
    /// <param name="Mode">Whether the dashboard asks for a password.</param>
    /// <param name="Source">Which input supplied the credential; null in open mode.</param>
    /// <param name="Credential">The credential's non-secret description; null in open mode.</param>
    internal sealed record AuthStatusResponse(AuthMode Mode, CredentialSource? Source, AuthCredentialInfo? Credential)
    {
        /// <summary>Describes the loaded credential. A caller that is not signed in is not shown the path.</summary>
        public static AuthStatusResponse From(CredentialProvider credentials, bool showCredential = false)
        {
            ArgumentNullException.ThrowIfNull(credentials);

            if (credentials.Verifier is not { } verifier)
                return new AuthStatusResponse(credentials.Mode, null, null);

            var credential = showCredential
                ? new AuthCredentialInfo(
                    credentials.CredentialPath ?? string.Empty,
                    PasswordHash.Algorithm,
                    verifier.MemorySizeKiB,
                    verifier.Iterations,
                    verifier.Parallelism)
                : null;

            return new AuthStatusResponse(credentials.Mode, credentials.Source, credential);
        }
    }

    /// <summary>
    /// The parts of a credential an operator may need to see: the file it was read from and the
    /// algorithm and work factor a sign-in is checked with. The salt and the digest stay inside the
    /// process, so this is enough to confirm a deployment is wired up as intended and nothing more.
    /// </summary>
    internal sealed record AuthCredentialInfo(string Path, string Algorithm, int MemorySizeKiB, int Iterations, int Parallelism);
}
