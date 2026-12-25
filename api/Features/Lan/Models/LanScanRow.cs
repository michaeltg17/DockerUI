namespace DockerUI.Api.Features.Lan.Models
{
    /// <summary>
    /// One endpoint a scan reached, as a row of the scanner's list. A row is one <em>endpoint</em>
    /// (host, port) and nothing else: a machine running two services is two rows, which is the same
    /// shape as the cards it may become (<c>Lan:&lt;host&gt;:&lt;port&gt;</c>, see <see cref="Domain.AppKey"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A row is a finding, not a card: nothing a scan reached is on the dashboard until the operator
    /// selects it and asks for it. That is why the name and icon here are carried on the row instead of
    /// being written anywhere - only what is added becomes a record in the state file.
    /// </para>
    /// <para>
    /// The two members that decide which section of the list a row belongs to are independent: an
    /// endpoint can answer HTTP and already be a card, or be plain TCP and brand new. The wording of
    /// both is the dialog's, which is why they are codes and not sentences.
    /// </para>
    /// </remarks>
    internal sealed record LanScanRow(
        // The card this endpoint would become, and the card it already is: the endpoint's card key.
        string Key,
        string Host,
        int Port,
        // The url that opens it, built the way a card's url is built (no port on the scheme's own port).
        string Url,
        // What the card would be named by: its address, which is the only name an endpoint always has.
        string Name,
        // What the endpoint's own page called itself, when it had a page. Names the row better than
        // the address does; never stored with the row, because a row is not a record.
        string? Title = null,
        // The page's icon as a data uri, same as above.
        string? Icon = null,
        // Whether the endpoint answers HTTP. An endpoint that does not is not a service anyone would
        // open from a dashboard, and the dialog parks those in their own collapsed section.
        LanEndpointKind Kind = LanEndpointKind.Web,
        // Why this address is already on the dashboard, or null when nothing shows it yet.
        LanCoverageReason? Coverage = null,
        // The card that already opens this address, by its key - the one to point at. A card key, so
        // the dialog can name and find it in the grid it already has.
        string? CoveredBy = null);

    /// <summary>Whether an endpoint speaks HTTP.</summary>
    internal enum LanEndpointKind
    {
        /// <summary>It answered an HTTP request, so a card for it opens a page.</summary>
        Web,

        /// <summary>
        /// Something listens there but nothing answers HTTP - a share, a shell, a database. The port
        /// says what it is more often than the endpoint does, which is why the dialog labels these
        /// from its own table of well-known ports.
        /// </summary>
        Other,
    }

    /// <summary>
    /// Why a scan does not need to add an address it reached: a card already opens it. Three
    /// different things do that, and they are different answers - a runtime card says the app is
    /// deployed here, an operator's shortcut says somebody named it, a discovered card says a scan
    /// added it earlier (and maybe hid it on purpose).
    /// </summary>
    internal enum LanCoverageReason
    {
        /// <summary>A docker or kubernetes card publishes that address.</summary>
        CoveredByRuntime,

        /// <summary>A shortcut the operator typed opens that address.</summary>
        ExistingShortcut,

        /// <summary>
        /// A discovered card for that endpoint already exists - added by an earlier scan, or hidden by
        /// the operator, which is a reason to leave it out that only a person can have.
        /// </summary>
        ExistingCard,
    }
}
