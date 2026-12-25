namespace DockerUI.Api.Features.Lan.Models
{
    /// <summary>
    /// One service found on the LAN: one endpoint (host, port), as the url that opens it. A host
    /// running several web services yields several findings; they are deduped by url.
    /// </summary>
    /// <remarks>
    /// No name here: the card's name follows from the endpoint (AppKey.DefaultNameOf), and what the
    /// scan learns beyond the address - the page title and favicon - is stored with the card in the
    /// dashboard's state file, not carried in the finding.
    /// </remarks>
    internal sealed record LanFinding(string Url);
}
