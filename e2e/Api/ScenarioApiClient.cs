using System.Text;
using System.Text.Json;
using E2E.Environments;

namespace E2E.Api;

/// <summary>
/// A scenario's HTTP surface, asked at the wire level.
/// </summary>
/// <remarks>
/// <para>
/// Two things this is deliberately not. It is not a typed client: there are no records mirroring the API's
/// DTOs, because a test that speaks the API's own JSON pins the contract a second client would consume, not
/// the C# types behind it. And it is not a place to write urls inline: every route is a named method here, so
/// when a route moves - as card keys moved from path segments to <c>?app=</c> values - the change is one file,
/// and the tests that assert what a guard answers keep asserting it.
/// </para>
/// <para>
/// Request bodies are given as JSON text for the same reason: the guard under test is often about a body a UI
/// could never produce (an empty list, a name that is only spaces, a body that is not JSON at all), and the
/// shortest honest way to send one is to write it.
/// </para>
/// <para>
/// It covers the routes a scenario's dashboard answers without a session. Sign-in, <c>auth/me</c> and the health
/// probes are deliberately absent: those need a cookie container and are the auth scenarios' own business, and
/// adding them here is the next step for this harness, not a route to paste in.
/// </para>
/// </remarks>
sealed class ScenarioApiClient(ScenarioEnvironment environment) : IDisposable
{
    readonly HttpClient client = new()
    {
        BaseAddress = environment.BaseUrl,

        // A scenario's dashboard is up before its tests run (its fixture waits for it), so a request that
        // takes minutes is a request that will not answer - and a hung request would otherwise hold the
        // whole collection, which runs one scenario at a time.
        Timeout = TimeSpan.FromSeconds(30),
    };

    public void Dispose() => client.Dispose();

    // ---------------------------------------------------------------- the cards the runtime and the operator made

    public async Task<JsonElement> GetAppsAsync(CancellationToken cancellationToken)
        => await GetJsonAsync("api/apps", cancellationToken).ConfigureAwait(false);

    /// <summary>The cards the grid does not show, which the hide verb and the state file still speak of.</summary>
    public async Task<JsonElement> GetHiddenAppsAsync(CancellationToken cancellationToken)
        => await GetJsonAsync("api/apps/hidden", cancellationToken).ConfigureAwait(false);

    public Task<HttpResponseMessage> StartAppAsync(string cardKey, CancellationToken cancellationToken)
        => PostAsync($"api/apps/start{AppQuery(cardKey)}", null, cancellationToken);

    public Task<HttpResponseMessage> StopAppAsync(string cardKey, CancellationToken cancellationToken)
        => PostAsync($"api/apps/stop{AppQuery(cardKey)}", null, cancellationToken);

    public Task<HttpResponseMessage> RestartAppAsync(string cardKey, CancellationToken cancellationToken)
        => PostAsync($"api/apps/restart{AppQuery(cardKey)}", null, cancellationToken);

    public Task<HttpResponseMessage> MarkAppSeenAsync(string cardKey, CancellationToken cancellationToken)
        => PostAsync($"api/apps/seen{AppQuery(cardKey)}", null, cancellationToken);

    /// <summary>The card-settings verb, with the body exactly as given - a merge patch, or anything else.</summary>
    public Task<HttpResponseMessage> SetAppSettingsAsync(string cardKey, string jsonBody, CancellationToken cancellationToken)
        => PutAsync($"api/apps/settings{AppQuery(cardKey)}", jsonBody, cancellationToken);

    public Task<HttpResponseMessage> SetAppVisibilityAsync(string cardKey, string jsonBody, CancellationToken cancellationToken)
        => PutAsync($"api/apps/visibility{AppQuery(cardKey)}", jsonBody, cancellationToken);

    public Task<HttpResponseMessage> SplitAppAsync(string cardKey, string jsonBody, CancellationToken cancellationToken)
        => PostAsync($"api/apps/split{AppQuery(cardKey)}", jsonBody, cancellationToken);

    public Task<HttpResponseMessage> JoinAppAsync(string cardKey, CancellationToken cancellationToken)
        => PostAsync($"api/apps/join{AppQuery(cardKey)}", null, cancellationToken);

    /// <summary>The order endpoint, with the body exactly as given (an explicit order, or an empty one to clear it).</summary>
    public Task<HttpResponseMessage> SetAppOrderAsync(string jsonBody, CancellationToken cancellationToken)
        => PutAsync("api/apps/order", jsonBody, cancellationToken);

    /// <summary>One card's logs, as the endpoint answers them, so a test can read the bytes and the flags the dialog renders.</summary>
    public Task<JsonElement> GetAppLogsAsync(string cardKey, CancellationToken cancellationToken)
        => GetJsonAsync($"api/apps/logs{AppQuery(cardKey)}", cancellationToken);

    // ---------------------------------------------------------------- the shortcuts an operator typed

    public async Task<JsonElement> GetShortcutsAsync(CancellationToken cancellationToken)
        => await GetJsonAsync("api/shortcuts", cancellationToken).ConfigureAwait(false);

    public Task<HttpResponseMessage> CreateShortcutAsync(string jsonBody, CancellationToken cancellationToken)
        => PostAsync("api/shortcuts", jsonBody, cancellationToken);

    /// <summary>
    /// Addresses the shortcut by the name it carries in 'DockerUI:Shortcuts', as the API does: a query value,
    /// escaped. A name with a slash, a hash or a space is therefore tested through the same path a card key
    /// takes, not around it.
    /// </summary>
    public Task<HttpResponseMessage> UpdateShortcutAsync(string name, string jsonBody, CancellationToken cancellationToken)
        => PutAsync($"api/shortcuts{Query(("name", name))}", jsonBody, cancellationToken);

    public Task<HttpResponseMessage> DeleteShortcutAsync(string name, CancellationToken cancellationToken)
        => SendAsync(HttpMethod.Delete, $"api/shortcuts{Query(("name", name))}", null, cancellationToken);

    // ---------------------------------------------------------------- the dashboard's own settings

    /// <summary>
    /// The settings route, spelled once. A page test that needs the same-origin url a browser would use
    /// takes it from here rather than writing the route a second time.
    /// </summary>
    public const string SettingsRoute = "api/settings";

    public async Task<JsonElement> GetSettingsAsync(CancellationToken cancellationToken)
        => await GetJsonAsync(SettingsRoute, cancellationToken).ConfigureAwait(false);

    /// <summary>The icon catalog the card dialogs offer from.</summary>
    public Task<JsonElement> GetIconsAsync(CancellationToken cancellationToken)
        => GetJsonAsync("api/icons", cancellationToken);

    /// <summary>
    /// Asks the catalog what icon it would choose. The two query names say what the caller is holding - the title
    /// a card would carry, or the container image references a runtime publishes - and the image one repeats, so a
    /// test that means to send two of them sends two, exactly as the card dialog does.
    /// </summary>
    public Task<JsonElement> SuggestIconAsync(string cardName, string[] containerImages, CancellationToken cancellationToken)
    {
        var values = new List<(string Name, string Value)> { ("cardName", cardName) };
        values.AddRange(containerImages.Select(image => ("containerImage", image)));
        return GetJsonAsync($"api/icons/suggest{Query([.. values])}", cancellationToken);
    }

    /// <summary>
    /// The same call with the query written by the test. The case this exists for is a call this UI never makes -
    /// a client that still sends the parameter names an older build read - and no amount of naming the arguments
    /// would let a test ask that.
    /// </summary>
    public Task<JsonElement> SuggestIconWithRawQueryAsync(string query, CancellationToken cancellationToken)
        => GetJsonAsync($"api/icons/suggest?{query}", cancellationToken);

    /// <summary>
    /// Restarts the dashboard's own container. No card key is given: no app list names that card, so the api
    /// resolves its own key - which is why this verb and <c>api/self/stop</c> sit beside the card verbs.
    /// </summary>
    public Task<HttpResponseMessage> RestartSelfAsync(CancellationToken cancellationToken)
        => PostAsync("api/self/restart", null, cancellationToken);

    // ---------------------------------------------------------------- the one LAN scan

    public async Task<JsonElement> GetLanScanAsync(CancellationToken cancellationToken)
        => await GetJsonAsync("api/lan/scan", cancellationToken).ConfigureAwait(false);

    public Task<HttpResponseMessage> StartLanScanAsync(string jsonBody, CancellationToken cancellationToken)
        => PostAsync("api/lan/scan", jsonBody, cancellationToken);

    public Task<HttpResponseMessage> RescanLanCardAsync(string cardKey, CancellationToken cancellationToken)
        => PostAsync($"api/lan/rescan{AppQuery(cardKey)}", null, cancellationToken);

    /// <summary>Stops the scan where it stands; the counts it reached stay in the snapshot.</summary>
    public Task<HttpResponseMessage> CancelLanScanAsync(CancellationToken cancellationToken)
        => PostAsync("api/lan/scan/cancel", null, cancellationToken);

    /// <summary>Turns the chosen rows of a scan into cards - the only way a finding becomes a card.</summary>
    public Task<HttpResponseMessage> AddLanCardsAsync(string jsonBody, CancellationToken cancellationToken)
        => PostAsync("api/lan/scan/add", jsonBody, cancellationToken);

    // ---------------------------------------------------------------- the API described for another client

    /// <summary>
    /// The OpenAPI document this dashboard describes itself with. Asked here for the same reason the routes are
    /// named here: a client that is not this UI builds its calls from that document, so what it says about a
    /// route is part of what that route does.
    /// </summary>
    public async Task<JsonElement> GetOpenApiDocumentAsync(CancellationToken cancellationToken)
        => await GetJsonAsync("api/openapi.json", cancellationToken).ConfigureAwait(false);

    // ---------------------------------------------------------------- the routes that have no endpoint

    /// <summary>
    /// A path with no endpoint behind it, asked as a plain GET. The path is written by the test on purpose:
    /// what is under test is the answer to a route that does not exist, so there is no named route to call -
    /// and the same method serves an unmatched path under <c>api/</c> and an unmatched path that belongs to
    /// the SPA, which is the difference the answer has to get right.
    /// </summary>
    public Task<HttpResponseMessage> GetUnmappedRouteAsync(string path, CancellationToken cancellationToken)
        => SendAsync(HttpMethod.Get, path, null, cancellationToken);

    // ---------------------------------------------------------------- the answer of a rejected request

    /// <summary>
    /// A rejected request read as the RFC 9457 document it is, with the transport status next to it - so a
    /// test can say both what the API answered and that the answer was the problem document rather than an
    /// HTML error page or an empty body.
    /// </summary>
    public static async Task<ProblemResponse> ReadProblemAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        // Not every answer is a problem document: a proxy or the host can answer an HTML error page, and a
        // test that asserts 'the answer was a problem document' has to be able to say it is not.
        using JsonDocument? document = IsJson(body) ? JsonDocument.Parse(body) : null;
        var root = document is null ? default : document.RootElement.Clone();

        return new ProblemResponse(
            (int)response.StatusCode,
            response.Content.Headers.ContentType?.MediaType,
            root,
            Text(root, "type"),
            Text(root, "title"),
            Text(root, "detail"),
            Text(root, "instance"),
            Count(root, "status"),
            body);
    }

    /// <summary>A body is read as JSON only when it is a JSON object; an empty body or an HTML page is not.</summary>
    static bool IsJson(string body)
    {
        var start = body.AsSpan().TrimStart();
        return !start.IsEmpty && start[0] == '{';
    }

    /// <summary>A member of a JSON object as text, or null when the document is not an object or lacks it.</summary>
    static string? Text(JsonElement document, string member) =>
        document.ValueKind == JsonValueKind.Object && document.TryGetProperty(member, out var value)
            ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText()
            : null;

    /// <summary>A member of a JSON object as a number, or null when it is absent or not one.</summary>
    static int? Count(JsonElement document, string member) =>
        document.ValueKind == JsonValueKind.Object
        && document.TryGetProperty(member, out var value)
        && value.ValueKind == JsonValueKind.Number
            ? value.GetInt32()
            : null;

    // ---------------------------------------------------------------- the verbs

    async Task<JsonElement> GetJsonAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        return document.RootElement.Clone();
    }

    Task<HttpResponseMessage> PostAsync(string path, string? jsonBody, CancellationToken cancellationToken)
        => SendAsync(HttpMethod.Post, path, jsonBody, cancellationToken);

    Task<HttpResponseMessage> PutAsync(string path, string? jsonBody, CancellationToken cancellationToken)
        => SendAsync(HttpMethod.Put, path, jsonBody, cancellationToken);

    async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? jsonBody, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, Build(path));

        if (jsonBody is not null)
            request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

        return await client.SendAsync(request, cancellationToken).ConfigureAwait(false);

        // The path is built here rather than passed as a Uri so the escape rules stay in one place: a value
        // that contains '/', '#' or a space has to arrive as the value the dashboard reads, and which half of
        // a url it lands in is decided by this escaping, not by the caller.
        Uri Build(string withQuery)
        {
            var separator = withQuery.IndexOf('?', StringComparison.Ordinal);
            var pathOnly = separator < 0 ? withQuery : withQuery[..separator];
            var uri = new Uri(client.BaseAddress!, pathOnly);

            return separator < 0 ? uri : new Uri(uri + withQuery[separator..]);
        }
    }

    /// <summary>The <c>?app=&lt;card key&gt;</c> every card verb is addressed by.</summary>
    static string AppQuery(string cardKey) => Query(("app", cardKey));

    static string Query(params (string Name, string Value)[] values)
    {
        var query = new StringBuilder();

        foreach (var (name, value) in values)
            query.Append(query.Length == 0 ? '?' : '&').Append(name).Append('=').Append(Uri.EscapeDataString(value));

        return query.ToString();
    }
}

/// <summary>
/// A problem document, as the HTTP response carried it. <see cref="Status"/> is the transport status, read from
/// the response rather than from the document, and <see cref="ContentType"/> is the media type the answer came
/// back as - the guard's contract says it is a problem document. <see cref="Body"/> is the whole document, for
/// the members a test needs beyond the standard ones, and <see cref="RawBody"/> is what the server sent when it
/// sent no document at all.
/// </summary>
sealed record ProblemResponse(
    int Status,
    string? ContentType,
    JsonElement Body,
    string? Type,
    string? Title,
    string? Detail,
    string? Instance,
    int? DocumentStatus,
    string RawBody);
