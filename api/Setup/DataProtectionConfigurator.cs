using Microsoft.AspNetCore.DataProtection;

namespace Api.Setup
{
    /// <summary>
    /// Where this deployment keeps the keys that sign its session cookie. Data protection's default
    /// key ring is per-process, which would end every session at a restart - and it would make the
    /// session's credential fingerprint useless, because a cookie could never outlive the process that
    /// issued it. Persisting the ring is what lets a restart keep people signed in and lets a rotated
    /// credential be the thing that signs them out.
    /// </summary>
    internal static class DataProtectionConfigurator
    {
        /// <summary>
        /// The key ring's directory name, relative to the directory the app keeps its state in (today
        /// its own directory; the state-path card moves that directory and this with it). A name of
        /// our own rather than data protection's runtime default, which follows the image's user and
        /// would silently orphan a volume an operator mounted.
        /// </summary>
        const string KeyRingDirectoryName = "data-protection";

        /// <summary>Points the session cookie's signing keys at the state directory.</summary>
        public static IServiceCollection PersistSessionKeys(this IServiceCollection services, string stateDirectory)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(stateDirectory);

            services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(KeyRingDirectoryPath(stateDirectory)));

            return services;
        }

        /// <summary>
        /// Creates the key ring directory. Called during startup, before any request can need a key:
        /// a state directory that will not take it should fail the boot naming the path, like the
        /// settings file and the credential file do, rather than sign ephemerally and quietly.
        /// </summary>
        public static void EnsureKeyRingDirectory(string stateDirectory)
        {
            ArgumentNullException.ThrowIfNull(stateDirectory);

            var path = KeyRingDirectoryPath(stateDirectory);

            try
            {
                Directory.CreateDirectory(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(
                    $"The session key ring directory '{path}' could not be created: {exception.Message}. " +
                    "The directory the dashboard is allowed to write to must be writable.", exception);
            }
        }

        static string KeyRingDirectoryPath(string stateDirectory) => Path.Combine(stateDirectory, KeyRingDirectoryName);
    }
}
