namespace DockerUI.Api.Domain;

/// <summary>
/// The grammar of a url this app can open: an absolute URI, exactly as a browser or another
/// runtime would be handed it. It is the API's half of what the UI's url field does - the UI
/// prefixes a scheme-less value with https so a bare domain works, so what the UI sends is
/// always absolute; this is what a client that is not the UI is held to.
/// </summary>
/// <remarks>
/// One rule on purpose. The same value read from the settings file, from a shortcut verb or from
/// a card's url override has to count as openable in all three places, or a settings file written
/// by hand and a request from an agent disagree about what the same card opens.
/// </remarks>
internal static class AbsoluteUrl
{
    /// <summary>
    /// The value, trimmed, when it can be opened; a 400 when it cannot. <paramref name="subject"/>
    /// is what the value belongs to - a shortcut, an app's url override - so one sentence explains
    /// both rejections and names the thing at fault. The trimmed text is what a caller stores:
    /// <see cref="Uri"/> accepts leading and trailing whitespace, and a stored url with spaces in
    /// it is a link that breaks somewhere else.
    /// </summary>
    public static string Validate(string? value, string subject) =>
        value is { } && Uri.TryCreate(value.Trim(), UriKind.Absolute, out _)
            ? value.Trim()
            : throw new BadHttpRequestException($"The {subject} url must be an absolute URL, e.g. https://example.com.");
}
