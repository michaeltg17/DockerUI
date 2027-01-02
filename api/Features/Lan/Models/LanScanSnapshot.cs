namespace DockerUI.Api.Features.Lan.Models
{
    /// <summary>
    /// Everything one LAN scan knows: whether it is running, what it is doing, and every endpoint it
    /// reached. This is what <c>GET /api/lan/scan</c> answers and what the hub pushes while a scan
    /// runs, so the dialog and a push are the same shape and neither has to be merged with anything.
    /// </summary>
    /// <remarks>
    /// The rows are the scan's own, held in memory for as long as the process keeps it. A scan's
    /// findings are not persisted anywhere: what the operator selects becomes a card, and a card is
    /// what has a record. Nothing else is.
    /// </remarks>
    internal sealed record LanScanSnapshot(
        LanScanStage Stage,
        // What the scan was asked for, so the dialog can show the range its numbers describe -
        // and null when no scan has run since this process started.
        LanScanOptions? Options = null,
        LanScanProgress? Progress = null,
        IReadOnlyList<LanScanRow> Rows = null!,
        // Why a scan stopped when it stopped on its own terms (a subnet it could not resolve). The
        // dialog words it; the reason is here so an answer over the hub needs no second call.
        string? Error = null)
    {
        public static LanScanSnapshot Idle { get; } = new(LanScanStage.Idle, Rows: []);
    }
}
