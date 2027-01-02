using DockerUI.Api.Features.Auth;

namespace DockerUI.Api.Setup
{
    /// <summary>
    /// The command-line verbs that run instead of the dashboard: printing a password hash and
    /// checking one. They exist because the credential the dashboard reads is a PHC string, and the
    /// shortest way to produce one on any host is this image itself
    /// ('docker run --rm -i ghcr.io/… --hash-password') - a Windows host has no 'argon2' or
    /// 'mkpasswd' to hand, and Git Bash's 'mkpasswd' is MSYS's path converter, not a hasher.
    ///
    /// It is a convenience, not a lock-in: the format is the standard one, so a blob from 'argon2',
    /// 'mkpasswd -m argon2', libsodium or PHP's 'password_hash' is read the same way.
    ///
    /// The password always comes from stdin, never from an argument: an argument would land in the
    /// shell history, in 'docker inspect' output and in any process listing.
    /// </summary>
    internal static class PasswordCommands
    {
        /// <summary>Prints a hash for the password on stdin.</summary>
        public const string HashVerb = "--hash-password";

        /// <summary>Checks the password on stdin against the hash given as the next argument.</summary>
        public const string VerifyVerb = "--verify-password";

        /// <summary>Whether the command line asks for one of these verbs rather than the dashboard.</summary>
        public static bool IsRequested(string[] args) =>
            args.Length > 0 && (args[0] == HashVerb || args[0] == VerifyVerb);

        /// <summary>
        /// Runs the requested verb and returns its exit code: 0 on success, 1 when a password does
        /// not match the hash (a script can test that directly), 2 when the command itself was
        /// incomplete - no password on stdin, a missing or unreadable hash argument.
        /// </summary>
        public static int Run(string[] args)
        {
            ArgumentNullException.ThrowIfNull(args);

            if (!IsRequested(args))
                throw new ArgumentException($"Neither '{HashVerb}' nor '{VerifyVerb}' was requested.", nameof(args));

            var password = ReadPasswordFromStdin();

            if (password.Length == 0)
            {
                Console.Error.WriteLine(
                    $"No password on stdin. Pipe it in, so it stays out of the shell history and " +
                    $"out of 'docker inspect': echo 'the password' | docker run --rm -i <image> {HashVerb}");
                return 2;
            }

            if (args[0] == HashVerb)
            {
                Console.WriteLine(PasswordHash.Create(password));
                return 0;
            }

            if (args.Length < 2)
            {
                Console.Error.WriteLine($"usage: {VerifyVerb} '<argon2id hash>'  (the password is read from stdin)");
                return 2;
            }

            if (!PasswordHash.TryParse(args[1], out var stored, out var reason))
            {
                Console.Error.WriteLine($"That is not a password hash this build can verify: {reason}.");
                return 2;
            }

            var matches = PasswordHash.Verify(password, stored);

            // CA1303: command-line output, not a localizable message - this app has no resource
            // tables, and the two words are what a calling script tests for.
#pragma warning disable CA1303
            Console.WriteLine(matches ? "ok" : "mismatch");
#pragma warning restore CA1303

            return matches ? 0 : 1;
        }

        /// <summary>
        /// The password as typed or piped: the trailing newline a shell adds and a leading byte-order
        /// mark are not part of it, but any other surrounding character is (a password may contain
        /// spaces). The same rule the credential file is read with.
        /// </summary>
        static string ReadPasswordFromStdin()
        {
            var input = Console.In.ReadToEnd();

            return string.IsNullOrEmpty(input)
                ? string.Empty
                : input.TrimStart('\uFEFF').TrimEnd('\r', '\n');
        }
    }
}
