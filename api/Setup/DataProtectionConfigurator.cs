using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.Options;
using DockerUI.Api.Settings;

namespace DockerUI.Api.Setup;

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
    /// The key ring's directory name, relative to the directory the app keeps its state in. A name
    /// of our own rather than data protection's runtime default, which follows the image's user and
    /// would silently orphan a volume an operator mounted.
    /// </summary>
    const string KeyRingDirectoryName = "data-protection";

    /// <summary>Points the session cookie's signing keys at the state directory.</summary>
    public static IServiceCollection PersistSessionKeys(this IServiceCollection services, string stateDirectory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(stateDirectory);

        var keyRingDirectory = new DirectoryInfo(KeyRingDirectoryPath(stateDirectory));

        // 'KeyManagementOptions.XmlRepository' is the hook data protection offers for where its keys
        // live, and this is the same shape its own 'PersistKeysToFileSystem' registers. The
        // repository it would build is the one KeyRingStore replaces: that one writes each key
        // through the system temporary directory before copying it here.
        services.AddDataProtection();
        services.AddSingleton<IConfigureOptions<KeyManagementOptions>>(provider =>
            new ConfigureOptions<KeyManagementOptions>(options =>
                options.XmlRepository = new KeyRingStore(
                    keyRingDirectory,
                    provider.GetRequiredService<ILoggerFactory>())));

        return services;
    }

    /// <summary>
    /// Creates the key ring's directory and proves a key can be written into it. Called during
    /// startup, before any request can need a key: a state directory that will not take it should
    /// fail the boot naming the path, like the settings file and the credential file do, rather
    /// than sign ephemerally and quietly.
    ///
    /// Proving the write rather than only the directory is the point. The repository reports a
    /// failed key as a log line and carries on, so a ring that can never hold a key looks healthy
    /// until someone wonders why nobody stays signed in - and creating a directory succeeds even
    /// when that directory belongs to somebody else.
    /// </summary>
    public static void EnsureKeyRingWritable(string stateDirectory)
    {
        ArgumentNullException.ThrowIfNull(stateDirectory);

        var path = KeyRingDirectoryPath(stateDirectory);

        var failure = AppStateLocation.TryWriteProbe(path);
        if (failure is not null)
        {
            throw new InvalidOperationException(
                $"The session key ring directory '{path}' is not writable: {failure.Message}. " +
                "The keys that sign a session cookie are stored in it, so the directory the " +
                "dashboard is allowed to write to must be writable for uid 1000.", failure);
        }
    }

    static string KeyRingDirectoryPath(string stateDirectory) => Path.Combine(stateDirectory, KeyRingDirectoryName);
}
