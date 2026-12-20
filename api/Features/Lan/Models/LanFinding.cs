namespace Api.Features.Lan.Models
{
    /// <summary>
    /// One service found on the LAN: one endpoint (host, port). <see cref="Name"/> is the card's
    /// name - the address, plus the port when the url would not show it - and <see cref="Url"/> is
    /// what the card opens. A host running several web services yields several findings; they are
    /// deduped by url, never by name.
    /// </summary>
    internal sealed record LanFinding(string Name, string Url);
}
