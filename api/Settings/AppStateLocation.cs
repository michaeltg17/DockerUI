namespace DockerUI.Api.Settings;

/// <summary>
/// The directory this deployment keeps the files it writes itself: the data-protection key
/// ring that signs a session cookie, and the app-state file. It is chosen once, at boot, from
/// 'DockerUI:DataPath'; unset, it is the directory the application runs from, which is where
/// those files have always been.
///
/// A setting rather than an environment-variable convention on purpose: the directory and the
/// mount that satisfies it are deployment layout, and they have to be reviewed next to each
/// other. The settings file itself does not move with it — it stays where the deployment
/// mounted it, because that mount is how an operator keeps it under version control.
/// </summary>
internal sealed class AppStateLocation
{
    /// <summary>
    /// The name <see cref="TryWriteProbe"/> writes and removes while it is deciding. A dot-prefixed
    /// name so it is not mistaken for one of the files that live here.
    /// </summary>
    const string WriteProbeFileName = ".write-probe";

    /// <summary>
    /// The state directory, always absolute. Blank is impossible: <see cref="Resolve"/> falls
    /// back to the application's own directory, which is never blank.
    /// </summary>
    public string DirectoryName { get; }

    public AppStateLocation(string directoryName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryName);
        DirectoryName = directoryName;
    }

    /// <summary>A file inside the state directory.</summary>
    public string FilePath(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        return Path.Combine(DirectoryName, fileName);
    }

    /// <summary>
    /// Reads 'DockerUI:DataPath' (a relative value is taken relative to the application's own
    /// directory) and checks that the result can be written. Called while the host is still
    /// being built, so a state directory that will not take the key ring or the state file
    /// fails the boot naming the path — the same rule the settings file and the credential
    /// file follow. A missing directory is not an error: like the settings file's, it is
    /// created on first use, which is also what makes an empty named volume usable.
    /// </summary>
    public static AppStateLocation Resolve(IConfiguration configuration, string contentRootPath)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentRootPath);

        var configured = configuration[$"{DockerUISettings.Section}:{nameof(DockerUISettings.DataPath)}"];

        var directory = string.IsNullOrWhiteSpace(configured)
            ? contentRootPath
            : Path.IsPathRooted(configured)
                ? configured
                : Path.Combine(contentRootPath, configured);

        var location = new AppStateLocation(Path.GetFullPath(directory));
        location.EnsureWritable();

        return location;
    }

    /// <summary>
    /// Creates the directory when it is missing and tries to write a file in it. Returns null when
    /// the directory took it, otherwise the exception that says why it did not. The state directory
    /// and the key ring inside it are both checked this way; each caller words its own refusal,
    /// because only it knows what lives in that directory and what would make it writable.
    ///
    /// Creating a directory is not enough on its own: an empty named volume mounted over a path the
    /// image never created is root-owned, so the directory exists and uid 1000 still cannot write
    /// anything into it. An unwritable path surfaces as either of these (the settings store's probe
    /// sees the same pair); both mean 'this deployment cannot keep its files here'.
    /// </summary>
    public static Exception? TryWriteProbe(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        var probe = Path.Combine(directory, WriteProbeFileName);

        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(probe, string.Empty);

            try
            {
                File.Delete(probe);
            }
            catch (IOException)
            {
                // A leftover probe file is harmless; what matters is that the write worked.
            }

            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return exception;
        }
    }

    void EnsureWritable()
    {
        var failure = TryWriteProbe(DirectoryName);
        if (failure is not null)
        {
            throw new InvalidOperationException(
                $"The state directory '{DirectoryName}' ('{DockerUISettings.Section}:{nameof(DockerUISettings.DataPath)}') " +
                "is not writable, and the session keys and the app state are written there: mount it " +
                "read-write for uid 1000, or remove the setting to keep the state next to the application.",
                failure);
        }
    }

    public override string ToString() => DirectoryName;
}
