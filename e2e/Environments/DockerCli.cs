using System.Diagnostics;

namespace E2E.Environments;

/// <summary>
/// Runs Docker CLI commands with captured output. Compose commands are executed from the
/// stack's own directory so the default project name and relative paths resolve as expected.
/// The tool overloads run other container-adjacent CLIs (kind, kubectl) the same way; the
/// environment overloads set variables for the command (compose interpolation).
/// </summary>
public static class DockerCli
{
    public static Task<DockerResult> RunAsync(
        string workingDirectory,
        string[] arguments,
        CancellationToken cancellationToken = default)
        => RunProcessAsync("docker", workingDirectory, arguments, null, cancellationToken);

    public static Task<DockerResult> RunAsync(
        string workingDirectory,
        string[] arguments,
        IReadOnlyDictionary<string, string> environment,
        CancellationToken cancellationToken = default)
        => RunProcessAsync("docker", workingDirectory, arguments, environment, cancellationToken);

    public static Task<DockerResult> RunToolAsync(
        string tool,
        string workingDirectory,
        string[] arguments,
        CancellationToken cancellationToken = default)
        => RunProcessAsync(tool, workingDirectory, arguments, null, cancellationToken);

    public static Task<DockerResult> RunToolAsync(
        string tool,
        string workingDirectory,
        string[] arguments,
        IReadOnlyDictionary<string, string> environment,
        CancellationToken cancellationToken = default)
        => RunProcessAsync(tool, workingDirectory, arguments, environment, cancellationToken);

    /// <summary>Runs the command and throws with the captured output if it fails.</summary>
    public static Task<DockerResult> EnsureSucceededAsync(
        string workingDirectory,
        string[] arguments,
        CancellationToken cancellationToken = default)
        => EnsureSucceededCoreAsync("docker", workingDirectory, arguments, null, cancellationToken);

    /// <summary>Runs the command and throws with the captured output if it fails.</summary>
    public static Task<DockerResult> EnsureSucceededAsync(
        string workingDirectory,
        string[] arguments,
        IReadOnlyDictionary<string, string> environment,
        CancellationToken cancellationToken = default)
        => EnsureSucceededCoreAsync("docker", workingDirectory, arguments, environment, cancellationToken);

    /// <summary>Runs the command and throws with the captured output if it fails.</summary>
    public static Task<DockerResult> EnsureSucceededToolAsync(
        string tool,
        string workingDirectory,
        string[] arguments,
        CancellationToken cancellationToken = default)
        => EnsureSucceededCoreAsync(tool, workingDirectory, arguments, null, cancellationToken);

    /// <summary>Runs the command and throws with the captured output if it fails.</summary>
    public static Task<DockerResult> EnsureSucceededToolAsync(
        string tool,
        string workingDirectory,
        string[] arguments,
        IReadOnlyDictionary<string, string> environment,
        CancellationToken cancellationToken = default)
        => EnsureSucceededCoreAsync(tool, workingDirectory, arguments, environment, cancellationToken);

    /// <summary>
    /// Runs a command with <paramref name="standardInput"/> on its stdin, and returns the result
    /// whatever the exit code. The image's password verbs read the password exactly that way
    /// ('echo the-password | docker run -i &lt;image&gt; --hash-password'), because as an argument it
    /// would sit in the shell history and in 'docker inspect' - so a test that cannot pipe stdin
    /// cannot run them at all.
    /// </summary>
    public static Task<DockerResult> RunWithStdinAsync(
        string workingDirectory,
        string[] arguments,
        string standardInput,
        CancellationToken cancellationToken = default)
        => RunProcessAsync("docker", workingDirectory, arguments, null, cancellationToken, standardInput);

    static async Task<DockerResult> EnsureSucceededCoreAsync(
        string tool,
        string workingDirectory,
        string[] arguments,
        IReadOnlyDictionary<string, string>? environment,
        CancellationToken cancellationToken)
    {
        var result = await RunProcessAsync(tool, workingDirectory, arguments, environment, cancellationToken);

        return result.Succeeded
            ? result
            : throw new InvalidOperationException(
                $"Command '{tool} {string.Join(' ', arguments)}' (in '{workingDirectory}') failed with exit code {result.ExitCode}." +
                $"\n--- stdout ---\n{result.StandardOutput}" +
                $"\n--- stderr ---\n{result.StandardError}");
    }

    static async Task<DockerResult> RunProcessAsync(
        string fileName,
        string workingDirectory,
        string[] arguments,
        IReadOnlyDictionary<string, string>? environment,
        CancellationToken cancellationToken,
        string? standardInput = null)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        using var process = new Process
        {
            StartInfo =
            {
                FileName = fileName,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            },
        };

        if (environment is not null)
        {
            foreach (var (name, value) in environment)
                process.StartInfo.Environment[name] = value;
        }

        foreach (var argument in arguments)
            process.StartInfo.ArgumentList.Add(argument);

        if (standardInput is not null)
            process.StartInfo.RedirectStandardInput = true;

        process.Start();

        var standardOutput = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var standardError = process.StandardError.ReadToEndAsync(cancellationToken);

        if (standardInput is not null)
        {
            // Closing the stream is part of the input: a command that reads to the end of stdin
            // ('Console.In.ReadToEnd') waits for EOF, and without it the container never answers.
            await process.StandardInput.WriteAsync(standardInput).ConfigureAwait(false);
            process.StandardInput.Close();
        }

        await process.WaitForExitAsync(cancellationToken);

        return new DockerResult(process.ExitCode, await standardOutput, await standardError);
    }
}
