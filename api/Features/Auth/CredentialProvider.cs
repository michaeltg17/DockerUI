using Api.Settings;
using System.Security.Cryptography;
using System.Text;

namespace Api.Features.Auth
{
    /// <summary>Where the credential came from, as the status endpoint reports it.</summary>
    internal enum CredentialSource
    {
        /// <summary>A file holding the dashboard password itself ('Auth:PasswordFile').</summary>
        PasswordFile,

        /// <summary>A file holding the password's Argon2id hash ('Auth:AdminPasswordHashFile').</summary>
        HashFile,
    }

    /// <summary>
    /// The dashboard's credential: read once at boot from the file the deployment supplies, held in
    /// memory from then on, and never written, returned or logged. It is input, not state - the only
    /// settings file the dashboard has is git-tracked, so a credential that lived in it would be a
    /// permanent copy in git history (see the plan card this class belongs to).
    ///
    /// Two input shapes, one verification path. A password file is hashed once per boot into an
    /// in-memory verifier and every attempt is checked through that same verifier, so the per-attempt
    /// memory-hard cost - the brake the login rate limiter relies on - is unchanged by the split.
    /// A hash file is verified as it stands, which is what lets a ConfigMap or a gitops value carry
    /// a verifier without the deployment holding the password itself.
    ///
    /// Changing the mode, the path or the file's contents takes a restart, and a restart is also what
    /// rotates the credential. <see cref="Fingerprint"/> changes with the file and every session
    /// carries it, so the sign-ins an old password created stop being accepted - a shared password
    /// that is rotated must sign out the people who signed in with it.
    /// </summary>
    internal sealed partial class CredentialProvider : IDisposable
    {
        /// <summary>The claim a session carries the fingerprint in.</summary>
        public const string FingerprintClaimType = "dockerui:credential";

        /// <summary>
        /// The key the fingerprint is keyed with, relative to the writable state directory (today
        /// the app's own directory; the state-path card moves that directory, and this with it). A
        /// raw digest of the credential would be guessable offline - a low-entropy password plus a
        /// known algorithm is enough to test a wordlist against a captured session - so the value is
        /// an HMAC under a secret only this deployment has. Generated once, like a password salt.
        /// </summary>
        public const string FingerprintKeyFile = "auth.key";

        /// <summary>Whether the dashboard asks for a password at all.</summary>
        public AuthMode Mode { get; }

        /// <summary>Which input supplied the credential, null in open mode.</summary>
        public CredentialSource? Source { get; }

        /// <summary>The file the credential was read from, for the status endpoint - never its contents.</summary>
        public string? CredentialPath { get; }

        /// <summary>
        /// The verifier attempts are checked against: the parsed hash file, or the verifier derived
        /// in memory from the password file. Its parameters are what the status endpoint reports.
        /// </summary>
        public Argon2Hash? Verifier { get; }

        /// <summary>
        /// A keyed digest of the credential, issued as a claim in every session. A session whose claim
        /// no longer matches the current credential is rejected, which is what makes rotating the
        /// credential sign out the sessions it created. Null in open mode, which issues no session.
        /// </summary>
        public string? Fingerprint { get; }

        /// <summary>
        /// One verification at a time: an Argon2id attempt at the accepted parameters holds tens of
        /// megabytes, so unbounded concurrent sign-ins would multiply that against a machine that is
        /// also running the services the dashboard shows.
        /// </summary>
        readonly SemaphoreSlim verificationGate = new(1, 1);

        CredentialProvider(AuthMode mode, CredentialSource? source, string? credentialPath, Argon2Hash? verifier, string? fingerprint)
        {
            Mode = mode;
            Source = source;
            CredentialPath = credentialPath;
            Verifier = verifier;
            Fingerprint = fingerprint;
        }

        /// <summary>Whether requests must carry a session for a password-protected dashboard.</summary>
        public bool IsPasswordRequired => Mode == AuthMode.Password;

        /// <summary>
        /// Reads the credential the 'DockerUI:Auth' section chooses. Every problem - a contradiction
        /// between the mode and a credential, a missing file, an empty file, a hash this build cannot
        /// verify - fails the boot with a message naming the setting or the path, because a dashboard
        /// that silently started without a credential is a door left open.
        /// </summary>
        /// <param name="authSection">The 'DockerUI:Auth' configuration section.</param>
        /// <param name="stateDirectory">Where the generated fingerprint key lives.</param>
        /// <param name="logger">Receives the mode, the path and the work factor - never the credential.</param>
        public static CredentialProvider Load(IConfigurationSection authSection, string stateDirectory, ILogger logger)
        {
            ArgumentNullException.ThrowIfNull(authSection);
            ArgumentNullException.ThrowIfNull(stateDirectory);
            ArgumentNullException.ThrowIfNull(logger);

            var auth = authSection.Get<AuthSettings>() ?? new AuthSettings();

            var errors = DockerUISettingsValidator.ValidateAuth(auth).ToList();
            if (errors.Count > 0)
                throw new InvalidOperationException(string.Join(' ', errors));

            if (auth.Mode == AuthMode.Open)
            {
                LogAuthenticationOpen(logger);
                return new CredentialProvider(AuthMode.Open, null, null, null, null);
            }

            var key = LoadFingerprintKey(Path.Combine(stateDirectory, FingerprintKeyFile), logger);

            if (auth.AdminPasswordHashFile is { Length: > 0 } hashPath)
            {
                var contents = ReadCredentialFile(AuthSetting(nameof(AuthSettings.AdminPasswordHashFile)), hashPath);

                if (!PasswordHash.TryParse(contents, out var verifier, out var reason))
                    throw new InvalidOperationException(
                        $"The '{AuthSetting(nameof(AuthSettings.AdminPasswordHashFile))}' file '{hashPath}' does not hold a " +
                        $"password hash this build can verify: {reason}.");

                // What the boot log records about a credential: the algorithm and work factor, never
                // the salt, the digest or the password itself.
                var parameters = Describe(verifier);
                LogAuthenticationFromHashFile(logger, hashPath, parameters);

                return new CredentialProvider(
                    AuthMode.Password,
                    CredentialSource.HashFile,
                    hashPath,
                    verifier,
                    FingerprintOf(key, contents));
            }

            if (auth.PasswordFile is { Length: > 0 } passwordPath)
            {
                var contents = ReadCredentialFile(AuthSetting(nameof(AuthSettings.PasswordFile)), passwordPath);

                // A verifier derived per boot and never written anywhere: it exists so a password file
                // is checked through the same memory-hard path as a hash file, not stored as a hash.
                var verifier = ParseOrThrow(PasswordHash.Create(contents), passwordPath);

                var parameters = Describe(verifier);
                LogAuthenticationFromPasswordFile(logger, passwordPath, parameters);

                return new CredentialProvider(
                    AuthMode.Password,
                    CredentialSource.PasswordFile,
                    passwordPath,
                    verifier,
                    FingerprintOf(key, contents));
            }

            // Unreachable in practice: ValidateAuth above rejects a password mode with no credential.
            // The compiler cannot see that, and a named failure beats a null dereference.
            throw new InvalidOperationException(
                $"The '{AuthSetting(nameof(AuthSettings.Mode))}' is '{nameof(AuthMode.Password)}' but no credential is supplied: " +
                $"set '{AuthSetting(nameof(AuthSettings.PasswordFile))}' to a file holding the dashboard password, or " +
                $"set '{AuthSetting(nameof(AuthSettings.AdminPasswordHashFile))}' to a file holding its Argon2id hash.");
        }

        /// <summary>Whether the password matches the credential; false when there is none or it differs.</summary>
        public bool Matches(string? password)
        {
            if (Verifier is null || string.IsNullOrEmpty(password))
                return false;

            verificationGate.Wait();
            try
            {
                return PasswordHash.Verify(password, Verifier);
            }
            finally
            {
                verificationGate.Release();
            }
        }

        /// <summary>Whether a session was issued for the credential that is current now.</summary>
        public bool SessionMatchesCredential(System.Security.Claims.ClaimsPrincipal principal)
        {
            ArgumentNullException.ThrowIfNull(principal);

            return Fingerprint is null
                ? principal.Identity?.IsAuthenticated == true
                : principal.FindFirst(FingerprintClaimType)?.Value == Fingerprint;
        }

        /// <summary>Releases the verification gate; the container disposes the provider at shutdown.</summary>
        public void Dispose() => verificationGate.Dispose();

        /// <summary>
        /// Names an auth setting the way the settings file nests it ('Auth:PasswordFile'), so a boot
        /// failure and the validator's messages name the same key.
        /// </summary>
        static string AuthSetting(string setting) =>
            string.Join(':', nameof(DockerUISettings.Auth), setting);

        /// <summary>
        /// Reads a credential file: the bytes as UTF-8 with the byte-order mark and the trailing
        /// newline that a text editor or 'echo' adds removed. A trailing newline is not part of the
        /// password, otherwise the ordinary 'echo secret > file' would sign nobody in.
        /// </summary>
        static string ReadCredentialFile(string settingName, string path)
        {
            string contents;

            try
            {
                contents = File.ReadAllText(path);
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(
                    $"The '{settingName}' file '{path}' could not be read: {exception.Message}");
            }

            contents = contents.TrimStart('\uFEFF').TrimEnd('\r', '\n');

            return contents.Length > 0
                ? contents
                : throw new InvalidOperationException($"The '{settingName}' file '{path}' is empty.");
        }

        /// <summary>
        /// Reads the deployment's fingerprint key, generating it on first boot. The file is created
        /// with the mode 0600 the credential files have; a directory that refuses it is a deployment
        /// error, so it fails the boot naming the path rather than silently re-keying every boot
        /// (which would sign everyone out on each restart).
        /// </summary>
        static byte[] LoadFingerprintKey(string path, ILogger logger)
        {
            try
            {
                if (File.Exists(path))
                    return ReadFingerprintKey(path);

                var generated = RandomNumberGenerator.GetBytes(FingerprintKeyBytes);

                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                };

                // The mode is set as the file is created, never chmod'd afterwards: between the two
                // there would be a moment when the key was readable by everyone on the host.
                if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD())
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

                using (var stream = new FileStream(path, options))
                    stream.Write(generated);

                LogFingerprintKeyGenerated(logger, path);
                return generated;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(
                    $"The session signing key '{path}' could not be read or created: {exception.Message}. " +
                    "The directory the dashboard is allowed to write to must be writable.", exception);
            }
        }

        static byte[] ReadFingerprintKey(string path)
        {
            var key = File.ReadAllBytes(path);

            // An existing file must look like a key: a truncated or hand-edited one is refused
            // rather than trusted.
            return key.Length >= MinimumFingerprintKeyBytes
                ? key
                : throw new InvalidOperationException(
                    $"The session signing key '{path}' is {key.Length} bytes; it must be at least {MinimumFingerprintKeyBytes}.");
        }

        static Argon2Hash ParseOrThrow(string phcString, string path) =>
            PasswordHash.TryParse(phcString, out var verifier, out var reason)
                ? verifier
                : throw new InvalidOperationException($"The verifier derived for the credential file '{path}' is not usable: {reason}.");

        static string Describe(Argon2Hash verifier) =>
            $"{PasswordHash.Algorithm} m={verifier.MemorySizeKiB},t={verifier.Iterations},p={verifier.Parallelism}";

        /// <summary>
        /// The session fingerprint: HMAC-SHA256 of the credential's contents under this deployment's
        /// key, truncated to <see cref="FingerprintBytes"/>. The credential itself never leaves the
        /// process; the digest only says whether the credential behind a sign-in is still current.
        /// </summary>
        static string FingerprintOf(byte[] key, string contents)
        {
            var digest = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(contents));
            return Convert.ToHexString(digest.AsSpan(0, FingerprintBytes));
        }

        [LoggerMessage(
            Level = LogLevel.Information,
            Message = "Authentication: open, no password is asked for.")]
        static partial void LogAuthenticationOpen(ILogger logger);

        [LoggerMessage(
            Level = LogLevel.Information,
            Message = "Authentication: a password is required, verified against the hash in '{Path}' ({Parameters}); changing it needs a restart.")]
        static partial void LogAuthenticationFromHashFile(ILogger logger, string path, string parameters);

        [LoggerMessage(
            Level = LogLevel.Information,
            Message = "Authentication: a password is required, read from '{Path}' ({Parameters}); changing it needs a restart.")]
        static partial void LogAuthenticationFromPasswordFile(ILogger logger, string path, string parameters);

        [LoggerMessage(
            Level = LogLevel.Information,
            Message = "Generated the session signing key '{Path}'; it is kept here and never published.")]
        static partial void LogFingerprintKeyGenerated(ILogger logger, string path);

        /// <summary>How many fingerprint bytes a session carries; far beyond any collision concern here.</summary>
        const int FingerprintBytes = 16;

        /// <summary>The length of a generated fingerprint key.</summary>
        const int FingerprintKeyBytes = 32;

        /// <summary>The shortest key an existing file may hold (a truncated or edited file is refused, not trusted).</summary>
        const int MinimumFingerprintKeyBytes = 16;
    }
}
