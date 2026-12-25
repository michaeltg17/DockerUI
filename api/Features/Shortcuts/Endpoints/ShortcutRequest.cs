namespace DockerUI.Api.Features.Shortcuts.Endpoints
{
    /// <summary>
    /// The body the create verb takes: the link itself (name, url, icon) and the color the new card
    /// should keep.
    /// </summary>
    /// <remarks>
    /// The color is not a member of the shortcut record — that record is what makes the link, and it
    /// is what is written to 'DockerUI:Shortcuts'. A color is a choice about the <em>card</em> the link
    /// becomes, so it is written to that card's settings entry ('DockerUI:Apps'), exactly where a color
    /// for any other card is written. It travels here because this is the one moment it cannot travel
    /// there on its own: the card-settings verb addresses a card by its key, and a shortcut that has not
    /// been created has no card to address yet.
    /// </remarks>
    internal sealed record ShortcutRequest(string Name, string Url, string? Icon, int? Color);
}
