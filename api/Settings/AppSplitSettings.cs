namespace DockerUI.Api.Settings
{
    /// <summary>
    /// The services one compose stack has split out into cards of their own: one entry of the
    /// 'DockerUI:AppSplits' list.
    /// </summary>
    /// <remarks>
    /// Like <see cref="AppUserSettings"/>, the stack is named by a <em>value</em> and not by a JSON
    /// property name: the configuration system splits object keys on ':', which a card key contains.
    /// </remarks>
    internal sealed record AppSplitSettings
    {
        /// <summary>
        /// The stack this entry splits: its card key, 'Docker:&lt;project&gt;' (see
        /// <see cref="DockerUI.Api.Domain.AppKey"/>). A service split out of it is keyed
        /// 'Docker:&lt;project&gt;:&lt;service&gt;' and titled by its service name.
        /// </summary>
        public string? Key { get; set; }

        /// <summary>
        /// The plain service names (as the compose file names them) shown as cards of their own.
        /// The stack card keeps the remaining services.
        /// </summary>
        public IReadOnlyCollection<string>? Services { get; set; }
    }
}
