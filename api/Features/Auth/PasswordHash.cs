using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace DockerUI.Api.Features.Auth
{
    /// <summary>
    /// Creates, parses and verifies the dashboard's admin password hash: an Argon2id PHC string,
    /// e.g. '$argon2id$v=19$m=19456,t=2,p=1$&lt;saltB64&gt;$&lt;hashB64&gt;'.
    /// Argon2id because a memory-hard function is the current default for a password a
    /// single-admin dashboard can be brute-forced against, and the PHC string because it is what
    /// every standard tool writes (<see cref="PhcString"/> is the grammar, this class is the policy:
    /// which identifier, version and work factor are accepted). The hash is what the deployment
    /// supplies - as a file, never in the settings - and the KDF also stays the per-attempt CPU
    /// brake the login rate limiter relies on.
    /// </summary>
    internal static class PasswordHash
    {
        /// <summary>The only algorithm identifier this build verifies (Argon2id, per the PHC registry).</summary>
        public const string Algorithm = "argon2id";

        /// <summary>The Argon2 version this build verifies: the one RFC 9106 and every current tool use.</summary>
        public const int AlgorithmVersion = PhcString.DefaultVersion;

        /// <summary>
        /// The memory cost <see cref="Create"/> uses, in KiB: OWASP's minimum Argon2id configuration
        /// (19 MiB, 2 iterations, 1 thread), which measures ~30 ms on a desktop CPU - comfortably
        /// inside a login request and heavy enough to make an offline guess expensive.
        /// </summary>
        public const int MemorySizeKiB = 19_456;

        /// <summary>The iteration count <see cref="Create"/> uses.</summary>
        public const int Iterations = 2;

        /// <summary>The parallelism <see cref="Create"/> uses.</summary>
        public const int Parallelism = 1;

        /// <summary>The lowest memory cost accepted, the same <see cref="MemorySizeKiB"/> the app writes.</summary>
        public const int MinimumMemorySizeKiB = MemorySizeKiB;

        /// <summary>The lowest iteration count accepted.</summary>
        public const int MinimumIterations = Iterations;

        /// <summary>The lowest parallelism accepted.</summary>
        public const int MinimumParallelism = Parallelism;

        /// <summary>
        /// The highest memory cost accepted, in KiB (1 GiB). A cost above this is a typo or a
        /// deliberate choice that would stall the login path and the machine behind it: OWASP's own
        /// note is that a work factor high enough to be inconvenient is itself a denial-of-service
        /// surface, so the floor and the ceiling are both checked.
        /// </summary>
        public const int MaximumMemorySizeKiB = 1_048_576;

        /// <summary>The highest iteration count accepted, for the same reason as the memory ceiling.</summary>
        public const int MaximumIterations = 1_000;

        /// <summary>The highest parallelism accepted. Verification is serialized, so more lanes only cost threads.</summary>
        public const int MaximumParallelism = 64;

        /// <summary>The salt length <see cref="Create"/> generates; the PHC Argon2 section allows 8-48 bytes.</summary>
        public const int SaltSizeBytes = 16;

        /// <summary>The digest length <see cref="Create"/> writes; the PHC Argon2 section allows 12-64 bytes.</summary>
        public const int DigestSizeBytes = 32;

        const int MinimumSaltSizeBytes = 8;
        const int MaximumSaltSizeBytes = 48;
        const int MinimumDigestSizeBytes = 12;
        const int MaximumDigestSizeBytes = 64;

        const string MemoryParameterName = "m";
        const string IterationsParameterName = "t";
        const string ParallelismParameterName = "p";

        /// <summary>Hashes a password with this build's parameters and returns the PHC string for it.</summary>
        public static string Create(string password)
        {
            ArgumentNullException.ThrowIfNull(password);

            var salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
            var digest = Derive(password, MemorySizeKiB, Iterations, Parallelism, salt, DigestSizeBytes);

            return PhcString.Format(
                Algorithm,
                AlgorithmVersion,
                [
                    new PhcParameter(MemoryParameterName, MemorySizeKiB),
                    new PhcParameter(IterationsParameterName, Iterations),
                    new PhcParameter(ParallelismParameterName, Parallelism),
                ],
                salt,
                digest);
        }

        /// <summary>
        /// The identifier of the hash format this build replaced ('PBKDF2-SHA256$&lt;iterations&gt;
        /// $&lt;saltB64&gt;$&lt;hashB64&gt;'). It is named only to be recognized and explained: nothing
        /// reads that format any more, and an operator whose deployment still carries one is told so.
        /// A literal is deliberate - no other code binds the removed setting it came from.
        /// </summary>
        public const string LegacyFormatId = "PBKDF2-SHA256";

        /// <summary>
        /// Parses and policy-checks a PHC string from the credential file: the identifier must be
        /// 'argon2id', the version 19, the parameters exactly 'm,t,p' in that order, and the work
        /// factor within the accepted range. The reason a blob is refused is returned for the boot
        /// message, so an operator sees which part of their file to fix.
        /// </summary>
        public static bool TryParse(
            string? encodedHash,
            [NotNullWhen(true)] out Argon2Hash? parsed,
            [NotNullWhen(false)] out string? failureReason)
        {
            parsed = null;

            // Checked before the grammar, which rejects the old identifier as an invalid PHC id: this
            // deployment's own earlier format deserves its own sentence.
            if (encodedHash is not null && encodedHash.StartsWith(LegacyFormatId, StringComparison.Ordinal))
            {
                failureReason =
                    $"it is a '{LegacyFormatId}' hash, the format this build replaced. This build reads PHC " +
                    $"strings ('$argon2id$v=19$m=<memory>,t=<iterations>,p=<parallelism>$<salt>$<hash>') - " +
                    "generate a new one with the '--hash-password' command and replace the file's contents";
                return false;
            }

            if (!PhcString.TryParse(encodedHash, out var sections, out failureReason))
                return false;

            if (sections.Id != Algorithm)
            {
                failureReason = $"its algorithm is '{sections.Id}' - this build verifies '{Algorithm}' " +
                    "(an 'argon2i' or 'argon2d' blob is a different function)";
                return false;
            }

            if (sections.Version != AlgorithmVersion)
            {
                failureReason = $"its Argon2 version is {sections.Version} - this build verifies {AlgorithmVersion}";
                return false;
            }

            var salt = sections.Salt;
            var digest = sections.Hash;

            if (salt is null || digest is null)
            {
                failureReason = "it has no salt or no hash section";
                return false;
            }

            if (salt.Length is < MinimumSaltSizeBytes or > MaximumSaltSizeBytes)
            {
                failureReason = $"its salt is {salt.Length} bytes - the format allows {MinimumSaltSizeBytes} to {MaximumSaltSizeBytes}";
                return false;
            }

            if (digest.Length is < MinimumDigestSizeBytes or > MaximumDigestSizeBytes)
            {
                failureReason = $"its hash is {digest.Length} bytes - the format allows {MinimumDigestSizeBytes} to {MaximumDigestSizeBytes}";
                return false;
            }

            if (!TryReadParameters(sections.Parameters, out var memory, out var iterations, out var parallelism, out failureReason))
                return false;

            if (memory is < MinimumMemorySizeKiB or > MaximumMemorySizeKiB ||
                iterations is < MinimumIterations or > MaximumIterations ||
                parallelism is < MinimumParallelism or > MaximumParallelism)
            {
                failureReason =
                    $"its work factor m={memory},t={iterations},p={parallelism} is outside the range this build accepts " +
                    $"(m {MinimumMemorySizeKiB}-{MaximumMemorySizeKiB}, t {MinimumIterations}-{MaximumIterations}, " +
                    $"p {MinimumParallelism}-{MaximumParallelism})";
                return false;
            }

            parsed = new Argon2Hash(memory, iterations, parallelism, salt, digest);
            return true;
        }

        /// <summary>Whether the password hashes to the stored digest; false for any other password.</summary>
        public static bool Verify(string? password, Argon2Hash stored)
        {
            ArgumentNullException.ThrowIfNull(stored);

            if (string.IsNullOrEmpty(password))
                return false;

            var actual = Derive(password, stored.MemorySizeKiB, stored.Iterations, stored.Parallelism, stored.Salt, stored.Digest.Length);
            return CryptographicOperations.FixedTimeEquals(actual, stored.Digest);
        }

        static bool TryReadParameters(
            IReadOnlyList<PhcParameter> parameters,
            out int memory,
            out int iterations,
            out int parallelism,
            [NotNullWhen(false)] out string? failureReason)
        {
            memory = iterations = parallelism = 0;
            failureReason = null;

            // The Argon2 section of the PHC format names these three and puts them in this order;
            // a blob missing or reordering them is not one this app can read without guessing.
            if (parameters.Count != 3 ||
                parameters[0].Name != MemoryParameterName ||
                parameters[1].Name != IterationsParameterName ||
                parameters[2].Name != ParallelismParameterName)
            {
                // The extra-secret clause is only worth saying when something else is in there: 'keyid'
                // and 'data' are valid in this format and carry a secret this app does not have, so a
                // blob written with one cannot be checked here at all - and would check wrong, not loudly.
                failureReason = $"its parameters are '{string.Join(',', parameters.Select(parameter => parameter.Name))}' " +
                    $"- the Argon2 format writes '{MemoryParameterName},{IterationsParameterName},{ParallelismParameterName}'" +
                    (parameters.Count > 3
                        ? " (a hash written with an extra secret or associated data cannot be checked here: this app keeps no such secret)"
                        : string.Empty);
                return false;
            }

            memory = parameters[0].Value;
            iterations = parameters[1].Value;
            parallelism = parameters[2].Value;
            return true;
        }

        static byte[] Derive(string password, int memorySizeKiB, int iterations, int parallelism, byte[] salt, int digestSizeBytes)
        {
            using var argon2 = new Argon2id(Encoding.UTF8.GetBytes(password))
            {
                Salt = salt,
                MemorySize = memorySizeKiB,
                Iterations = iterations,
                DegreeOfParallelism = parallelism,
            };

            return argon2.GetBytes(digestSizeBytes);
        }
    }

    /// <summary>
    /// A verified Argon2id verifier: its parameters, salt and digest, ready to check a password
    /// against. The parameters come from the file, so a deployment that raises the work factor
    /// keeps verifying its own hashes while new hashes use the build's defaults.
    /// </summary>
    internal sealed record Argon2Hash(int MemorySizeKiB, int Iterations, int Parallelism, byte[] Salt, byte[] Digest);
}
