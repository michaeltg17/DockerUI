using DockerUI.Api.Features.Lan.Models;

namespace DockerUI.Api.Features.Lan.Endpoints;

/// <summary>What a scan should look at: a CIDR range (absent is the default subnet) and the ports to sweep.</summary>
internal sealed record LanScanRequest(string? Subnet, LanPortRange? Ports);

/// <summary>
/// The rows of a scan's list that a person selected, by their card keys (<c>Lan:&lt;host&gt;:&lt;port&gt;</c>),
/// and whether the cards they become are hidden. One verb for both because the choice is the same act -
/// these endpoints are cards - with one flag for whether they are meant to be seen.
/// </summary>
internal sealed record LanCardsRequest(IReadOnlyList<string> Keys, bool Hidden);

/// <summary>What a scan verb made of the selection: the endpoints it wrote cards for.</summary>
internal sealed record LanCardsResult(IReadOnlyList<string> Keys, bool Hidden);

/// <summary>
/// The one LAN scan this process knows about: start it, read it, stop it, and turn the rows a person
/// selected into cards.
/// </summary>
/// <remarks>
/// All of a scan's verbs are here rather than one file per verb, because they are one job's control
/// surface and every one of them answers the same snapshot: the dialog reads <c>GET scan</c> to open,
/// starts with <c>POST scan</c>, and the rows it selects are addressed by the key of the card each one
/// would become - the endpoint's key, which is also what its record in the state file is keyed by.
/// </remarks>
internal static class LanScanEndpoint
{
    public static void Map(IEndpointRouteBuilder group)
    {
        group.MapGet("scan", (LanService lanService) => Results.Ok(lanService.Snapshot()))
            .WithSummary("Where the scan this dashboard knows about stands")
            .WithDescription("""
                One scan per process, kept in memory and never on disk: the snapshot says whether it is running,
                what it was asked to look at, how far each of its two passes has got, and the open endpoints it
                has found. A row says which card already covers that address, when one does - nothing is hidden or
                added by a scan on its own.
                """)
            .Produces<LanScanSnapshot>(StatusCodes.Status200OK);

        group.MapPost("scan", (LanScanRequest? request, LanService lanService) =>
            Results.Ok(lanService.StartScan(request?.Subnet, request?.Ports)))
            .WithSummary("Start looking for services on the network")
            .WithDescription("""
                Two passes: which addresses answer at all, then which of those answer on the ports of the range
                this request names. The subnet and the port range belong to the run, not to the settings, so they
                are here and nowhere else. Progress and counts arrive over the SignalR hub while it runs; this
                answer is the snapshot at the moment the scan started.
                """)
            .Produces<LanScanSnapshot>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("scan/cancel", (LanService lanService) => Results.Ok(lanService.CancelScan()))
            .WithSummary("Stop the scan where it stands")
            .WithDescription("The rows it already found stay in the list - stopping is not undoing.")
            .Produces<LanScanSnapshot>(StatusCodes.Status200OK);

        group.MapPost("scan/add", async (
            LanCardsRequest request,
            LanService lanService,
            CancellationToken cancellationToken) => Results.Ok(new LanCardsResult(
                await lanService.WriteCardsAsync(request.Keys, request.Hidden, cancellationToken).ConfigureAwait(false),
                request.Hidden)))
            .WithSummary("Make cards out of the rows a person chose")
            .WithDescription("""
                The rows are addressed by the key of the card each would become ('Lan:<host>:<port>'), which is
                also the key of its record in the state file. Nothing a scan merely reached is written: a record
                exists only for an endpoint a person turned into a card, and those rows leave the list.
                """)
            .Produces<LanCardsResult>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
