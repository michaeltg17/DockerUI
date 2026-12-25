namespace DockerUI.Api.Domain
{
    /// <summary>
    /// A link the dashboard's operator added: it opens <see cref="Url"/> and can carry an icon (or
    /// none, in which case the UI falls back to an initials icon). This is the operator's side of a
    /// card, stored in the 'DockerUI:Shortcuts' section of appsettings.json, because a shortcut
    /// exists because someone typed it in.
    /// </summary>
    /// <remarks>
    /// Only what makes the link is here. What the operator chooses about the <em>card</em> it becomes -
    /// hiding it, naming it, where it sits in the order - is the per-card setting of any other card
    /// too (<see cref="DockerUI.Api.Settings.AppUserSettings"/> and 'DockerUI:Order'), keyed by its card key
    /// (<c>Shortcut:&lt;name&gt;</c>): one rule covers hiding a container, a shortcut and a discovered
    /// service alike, and nothing has to be kept in step in two places.
    /// <para>
    /// A discovered LAN service is not here either: it exists because the dashboard saw it, so its
    /// address, page title and favicon are the dashboard's own record in the state file
    /// (<see cref="DockerUI.Api.Settings.ObservedLanCard"/>), keyed by the endpoint it opens.
    /// </para>
    /// </remarks>
    // CA1054: the url stays a plain string for friendly input validation and clean JSON round-tripping.
#pragma warning disable CA1054
    internal sealed record Shortcut(
        string Name,
        string Url,
        string? Icon = null);
#pragma warning restore CA1054
}
