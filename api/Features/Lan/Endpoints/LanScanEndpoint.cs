using Api.Features.Lan.Models;

namespace Api.Features.Lan.Endpoints;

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
        group.MapGet("scan", (LanService lanService) => Results.Ok(lanService.Snapshot()));

        group.MapPost("scan", (LanScanRequest? request, LanService lanService) =>
            Results.Ok(lanService.StartScan(request?.Subnet, request?.Ports)));

        group.MapPost("scan/cancel", (LanService lanService) => Results.Ok(lanService.CancelScan()));

        group.MapPost("scan/add", async (
            LanCardsRequest request,
            LanService lanService,
            CancellationToken cancellationToken) => Results.Ok(new LanCardsResult(
                await lanService.WriteCardsAsync(request.Keys, request.Hidden, cancellationToken).ConfigureAwait(false),
                request.Hidden)));
    }
}
