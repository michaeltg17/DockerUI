using System.Text;
using Docker.DotNet;
using Docker.DotNet.Models;

namespace DockerUI.Api.Features;

/// <summary>Reads a recent tail of a container's logs through the Docker daemon.</summary>
internal static class ContainerLogs
{
    public const string LogTailLines = "500";

    /// <summary>Bytes of one stream to hold while reading. A byte bound is what makes this read safe: the line bound the daemon applies does not bound its size (issue #241).</summary>
    const int WindowBytes = LogTail.MaxStreamBytes;

    const int ChunkBytes = 64 * 1024;

    public static async Task<(string Stdout, string Stderr)> ReadAsync(
        IContainerOperations containers,
        string containerId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(containers);

        //The dashboard's own containers run without a TTY, so the output stream is multiplexed.
        using var logs = await containers.GetContainerLogsAsync(
            containerId,
            false,
            new ContainerLogsParameters
            {
                ShowStdout = true,
                ShowStderr = true,
                Tail = LogTailLines,
            },
            cancellationToken).ConfigureAwait(false);

        // The frames are read here rather than handed to ReadOutputToEndAsync because that call
        // buffers the whole log, and a container's log is never rotated: its size is whatever the
        // container has ever printed, and a line bound does not bound that (a container redrawing
        // one status line printed 8 MB for what a terminal shows as one line). What is kept instead
        // is a rolling window of the newest bytes of each stream - both the bound and the answer,
        // because the newest frames are the ones a terminal would be showing.
        var stdout = new NewestBytes(WindowBytes);
        var stderr = new NewestBytes(WindowBytes);

        await ReadFramesAsync(logs, stdout, stderr, cancellationToken).ConfigureAwait(false);

        return (stdout.GetText(), stderr.GetText());
    }

    static async Task ReadFramesAsync(
        MultiplexedStream logs,
        NewestBytes stdout,
        NewestBytes stderr,
        CancellationToken cancellationToken)
    {
        var payload = new byte[ChunkBytes];

        while (true)
        {
            // One frame at a time: the daemon's own framing tells which stream a chunk belongs to,
            // so nothing here has to parse a header, and no chunk is ever kept twice.
            var frame = await logs.ReadOutputAsync(payload, 0, payload.Length, cancellationToken)
                .ConfigureAwait(false);

            if (frame.EOF)
            {
                return;
            }

            if (frame.Count == 0)
            {
                continue;
            }

            var target = frame.Target == MultiplexedStream.TargetStream.StandardError ? stderr : stdout;
            target.Append(payload.AsSpan(0, frame.Count));
        }
    }

    /// <summary>
    /// Holds the newest bytes of one stream: as newer bytes arrive older ones leave, so the memory
    /// this read can reach is a window, not the size of the log. Chunks are kept and dropped whole,
    /// which also means a UTF-8 character is never cut by the bound.
    /// </summary>
    sealed class NewestBytes(int maxBytes)
    {
        readonly List<byte[]> chunks = [];
        long bytes;

        public void Append(ReadOnlySpan<byte> chunk)
        {
            if (chunk.IsEmpty)
            {
                return;
            }

            chunks.Add(chunk.ToArray());
            bytes += chunk.Length;

            // Dropping only well past the bound keeps this list from being rebuilt for every chunk
            // of a large log; what it can hold stays bounded by twice the bound.
            if (bytes <= maxBytes * 2L)
            {
                return;
            }

            var index = 0;
            while (index < chunks.Count && bytes > maxBytes)
            {
                bytes -= chunks[index].Length;
                index++;
            }

            chunks.RemoveRange(0, index);
        }

        public string GetText()
        {
            // The newest whole chunks up to the bound - again, no character is ever cut.
            var kept = new List<byte[]>();
            var keptBytes = 0L;
            for (var index = chunks.Count - 1; index >= 0; index--)
            {
                var chunk = chunks[index];
                if (keptBytes + chunk.Length > maxBytes)
                {
                    break;
                }

                kept.Insert(0, chunk);
                keptBytes += chunk.Length;
            }

            var text = new byte[keptBytes];
            var offset = 0;
            foreach (var chunk in kept)
            {
                chunk.CopyTo(text, offset);
                offset += chunk.Length;
            }

            return Encoding.UTF8.GetString(text);
        }
    }
}
