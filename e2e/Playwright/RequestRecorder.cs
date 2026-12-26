namespace E2E.Playwright;

/// <summary>
/// Records the urls the page requests and lets callers wait until a specific one is made.
/// Attach to the page's <c>Request</c> event before navigating so no request is missed.
/// </summary>
sealed class RequestRecorder
{
    readonly Lock gate = new();

    readonly List<string> urls = [];

    public IReadOnlyList<string> Urls
    {
        get
        {
            lock (gate)
                return [.. urls];
        }
    }

    public void Record(string url)
    {
        lock (gate)
            urls.Add(url);
    }

    /// <summary>Waits until a request to the given path is recorded, or the timeout elapses.</summary>
    public async Task WaitForAsync(string path, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (true)
        {
            if (Contains(path))
                return;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"No request to '{path}' was made. Requested urls: {string.Join(", ", Urls)}");

            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(100, cancellationToken);
        }
    }

    bool Contains(string path)
    {
        lock (gate)
            return urls.Any(url => url.Contains(path, StringComparison.Ordinal));
    }
}
