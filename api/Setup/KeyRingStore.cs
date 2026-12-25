using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.Repositories;

namespace DockerUI.Api.Setup;

/// <summary>
/// Where this deployment keeps the keys that sign its session cookie: each key is written into the
/// key ring's own directory.
///
/// Data protection's own file repository does not do that. It writes each key to a file in the
/// system temporary directory (<c>Path.GetTempFileName()</c>, wherever that resolves) and copies it
/// into the ring afterwards, so the repository's own directory never decides where the scratch file
/// goes. A deployment with a read-only root and a perfectly writable state directory therefore
/// creates the ring, stores nothing in it, and says so only in the log: every session re-keys at
/// the next restart, exactly as if the ring had never been persisted at all.
///
/// Writing here instead of there is also what makes the boot guard honest: the directory the keys
/// land in is the one <see cref="DataProtectionConfigurator.EnsureKeyRingWritable"/> proved
/// writable, and the app's whole write surface stays what the deployment guide says it is - the
/// settings file, and the state directory. Nothing else in this application writes through the
/// system temporary directory.
///
/// Reading is left to the framework's repository: finding the ring's keys, and saying in the log
/// when one of them cannot be read, is what it is written for.
/// </summary>
internal sealed class KeyRingStore : IXmlRepository
{
    /// <summary>
    /// The extension a stored key is read back by. Data protection's key manager hands its
    /// repository a name without one ('key-&lt;guid&gt;') and its file store reads the ring by
    /// listing '*.xml', so a key written under a name that listing does not reach is a key that
    /// does not exist: measured, a key stored without this extension left the ring empty at the
    /// next boot and ended every session.
    /// </summary>
    const string KeyFileExtension = ".xml";

    /// <summary>
    /// The suffix of a key while it is being written. A key's name is never seen half-written: the
    /// file is renamed onto it, inside this same directory, which is atomic, and a leftover file
    /// does not match the pattern the reader lists.
    /// </summary>
    const string PartialSuffix = ".partial";

    readonly DirectoryInfo _directory;
    readonly FileSystemXmlRepository _reader;

    public KeyRingStore(DirectoryInfo directory, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        _directory = directory;
        _reader = new FileSystemXmlRepository(directory, loggerFactory);
    }

    public IReadOnlyCollection<XElement> GetAllElements() => _reader.GetAllElements();

    public void StoreElement(XElement element, string fileName)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        // A name with a separator in it would put the key outside the ring's directory, which is
        // the one thing this type exists to decide.
        if (Path.GetFileName(fileName) != fileName)
        {
            throw new ArgumentException($"'{fileName}' is not a file name.", nameof(fileName));
        }

        var finalName = Path.GetExtension(fileName).Length == 0 ? fileName + KeyFileExtension : fileName;
        var partialPath = PartialPathOf(finalName);

        try
        {
            element.Save(partialPath);
            File.Move(partialPath, Path.Combine(_directory.FullName, finalName), overwrite: true);
        }
        finally
        {
            TryDeletePartial(partialPath);
        }
    }

    string PartialPathOf(string fileName) => Path.Combine(_directory.FullName, fileName + PartialSuffix);

    static void TryDeletePartial(string partialPath)
    {
        try
        {
            File.Delete(partialPath);
        }
        catch (IOException)
        {
            // Either the rename already moved it, or the write failed and left a file no reader
            // looks at. Removing it is not what this path is for.
        }
    }
}
