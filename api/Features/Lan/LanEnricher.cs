using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;

namespace DockerUI.Api.Features.Lan
{
    /// <summary>
    /// What was learned about a service by opening it: its best page name, a favicon as a data URI, and
    /// whether the endpoint answered HTTP at all.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Whether the endpoint spoke HTTP is the only thing that separates a service a dashboard opens from
    /// a socket that answers on a port - a share, a shell, a database - and the scanner's list puts
    /// those in a section of their own. It is decided by this: an answer with any status code, or a
    /// certificate this process does not trust, is an HTTP answer; nothing answering, or not answering as
    /// HTTP, is not.
    /// </para>
    /// <para>
    /// A null <see cref="Title" /> is not a read that failed: it is also the answer for a page that was
    /// read and offered nothing that names the service, which is a different thing from a page that
    /// answered with a name.
    /// </para>
    /// </remarks>
    internal sealed record Enrichment(string? IconDataUri, string? Title, bool AnsweredHttp = false);

    /// <summary>
    /// Best-effort enrichment of a discovered service: fetches the page to read its name
    /// and fetches its favicon as a data URI, so the card shows a real name and icon
    /// instead of the bare address. The name comes from the first source the page offers:
    /// its title element, then the social meta titles ('og:title', 'twitter:title'), the
    /// 'application-name' meta, the text of the first level-one heading, and finally the
    /// 'og:site_name' meta — so a service whose page has no plain title still gets a
    /// meaningful card instead of one named by an ip.
    /// </summary>
    /// <remarks>
    /// Only a candidate that says something about the service is taken. A page that calls itself by its
    /// own address, by the status it answered with, or by the placeholder text a freshly installed server
    /// puts at its root has not named anything, and the answer for such an endpoint is the address its
    /// card key and url already carry: the last resort, and the only one that is always true.
    /// </remarks>
    internal sealed partial class LanEnricher(HttpClient http)
    {
        const int MaxIconBytes = 512 * 1024;

        // A page is read only to name the service, so its head and first heading are enough:
        // the read stops there instead of waiting for a large page to arrive in full.
        const int MaxHtmlBytes = 512 * 1024;
        const int HtmlReadChunkBytes = 8 * 1024;
        const int MaxTitleLength = 120;

        [GeneratedRegex("<link[^>]*>")]
        private static partial Regex CreateLinkTagRegex();

        [GeneratedRegex("rel\\s*=\\s*[\"']([^\"']+)[\"']", RegexOptions.IgnoreCase)]
        private static partial Regex CreateRelAttributeRegex();

        [GeneratedRegex("href\\s*=\\s*[\"']([^\"']+)[\"']", RegexOptions.IgnoreCase)]
        private static partial Regex CreateHrefAttributeRegex();

        [GeneratedRegex("<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
        private static partial Regex CreateTitleRegex();

        [GeneratedRegex("<meta[^>]*>", RegexOptions.IgnoreCase)]
        private static partial Regex CreateMetaTagRegex();

        [GeneratedRegex("(?:property|name)\\s*=\\s*[\"']([^\"']*)[\"']", RegexOptions.IgnoreCase)]
        private static partial Regex CreateMetaNameRegex();

        [GeneratedRegex("content\\s*=\\s*[\"']([^\"']*)[\"']", RegexOptions.IgnoreCase)]
        private static partial Regex CreateMetaContentRegex();

        [GeneratedRegex("<h1[^>]*>(.*?)</h1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
        private static partial Regex CreateH1Regex();

        [GeneratedRegex("<[^>]+>")]
        private static partial Regex CreateTagsRegex();

        // The code a status page leads with. It is removed before the name is read, because the words
        // after it are the server's reason phrase ('404 Not Found') while a number inside a real name
        // ('389 Directory Server') is part of that name.
        [GeneratedRegex(@"^\d{3}\s*")]
        private static partial Regex CreateStatusCodeRegex();

        public async Task<Enrichment> FetchAsync(Uri url, CancellationToken cancellationToken)
        {
            try
            {
                // The bytes are read and decoded here rather than asked of HttpClient as a string:
                // a service declaring a charset name .NET does not know ('charset=utf8' is a real
                // value services send, and browsers accept it) makes GetStringAsync throw, and that
                // one bad header would cost the title and the favicon link too — the whole reason
                // the page was opened.
                var (page, declaredCharset) = await ReadPageAsync(url, cancellationToken);
                var html = DecodeHtml(page, declaredCharset);
                var title = ExtractTitle(html, url);
                var icon = await ResolveIconAsync(html, url, cancellationToken);

                return new Enrichment(icon, title, AnsweredHttp: true);
            }
            // A status the service answers with is an HTTP answer even when it names nothing: a 404 or
            // a 401 page gives no title to use, but it says what speaks on that port. So does a
            // certificate this process does not trust - the handshake happened, only its trust failed.
            catch (HttpRequestException exception) when (
                exception.StatusCode is not null || exception.InnerException is AuthenticationException)
            {
                return new Enrichment(null, null, AnsweredHttp: true);
            }
#pragma warning disable CA1031 // Enrichment is best-effort; a down, slow, or non-HTTP service must not fail the scan.
            catch
            {
                return new Enrichment(null, null);
            }
#pragma warning restore CA1031
        }

        /// <summary>
        /// The page's leading bytes and the character set it declares. A page is read only to name
        /// the service, so reading stops at <see cref="MaxHtmlBytes"/> instead of waiting for
        /// whatever else the service keeps sending.
        /// </summary>
        async Task<(byte[] Page, string? Charset)> ReadPageAsync(Uri url, CancellationToken cancellationToken)
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var page = new MemoryStream(HtmlReadChunkBytes);
            var chunk = new byte[HtmlReadChunkBytes];

            var received = 0;

            while (received < MaxHtmlBytes)
            {
                var room = Math.Min(chunk.Length, MaxHtmlBytes - received);
                var read = await stream.ReadAsync(new Memory<byte>(chunk, 0, room), cancellationToken);

                if (read == 0)
                    break;

                await page.WriteAsync(new Memory<byte>(chunk, 0, read), cancellationToken);
                received += read;
            }

            return (page.ToArray(), CharsetOf(response.Content.Headers.ContentType));
        }

        /// <summary>The character set a Content-Type header names, if it names one.</summary>
        static string? CharsetOf(MediaTypeHeaderValue? contentType)
        {
            var charset = contentType?.Parameters
                .FirstOrDefault(parameter => string.Equals(parameter.Name, "charset", StringComparison.OrdinalIgnoreCase))
                ?.Value
                ?.Trim('"');

            return string.IsNullOrWhiteSpace(charset) ? null : charset;
        }

        /// <summary>
        /// The page as text, in the character set it declares when .NET knows that name and in
        /// UTF-8 otherwise: an unusable charset name says nothing about the bytes, which still
        /// carry the page. A byte-order mark is dropped, or it becomes the first character of a name.
        /// </summary>
        static string DecodeHtml(byte[] page, string? declaredCharset)
        {
            Encoding encoding;

            try
            {
                encoding = declaredCharset is null ? Encoding.UTF8 : Encoding.GetEncoding(declaredCharset);
            }
            // An unknown name ('utf8') or a code page this platform has is not an error to report:
            // it only means the declared character set cannot be the one to read the bytes with.
#pragma warning disable CA1031 // Any failure to resolve the declared charset means the bytes get read as UTF-8.
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
#pragma warning restore CA1031
            {
                encoding = Encoding.UTF8;
            }

            var text = encoding.GetString(page);

            return text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
        }

        /// <summary>
        /// The page's best display name: the first source that yields something usable,
        /// in order of how well it names the service rather than a page of it. A source that offers
        /// only the server's own words is passed over, and a page that never names its service yields
        /// null - the card is then named by its address, which is what its key and url already say.
        /// </summary>
        static string? ExtractTitle(string html, Uri url)
            => CleanTitle(CreateTitleRegex().Match(html).Groups[1].Value, url)
            ?? MetaContent(html, "og:title", url)
            ?? MetaContent(html, "twitter:title", url)
            ?? MetaContent(html, "application-name", url)
            ?? CleanTitle(CreateTagsRegex().Replace(CreateH1Regex().Match(html).Groups[1].Value, string.Empty), url)
            ?? MetaContent(html, "og:site_name", url);

        static string? MetaContent(string html, string name, Uri url)
        {
            foreach (Match tag in CreateMetaTagRegex().Matches(html))
            {
                var attribute = CreateMetaNameRegex().Match(tag.Value);

                if (!attribute.Success ||
                    !string.Equals(attribute.Groups[1].Value.Trim(), name, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (CleanTitle(CreateMetaContentRegex().Match(tag.Value).Groups[1].Value, url) is { } content)
                    return content;
            }

            return null;
        }

        /// <summary>
        /// Decodes entities, collapses whitespace, and keeps only what could name the service: nothing
        /// empty, nothing longer than a card can show, and nothing that is the endpoint's own address, a
        /// status, or a web server's placeholder text.
        /// </summary>
        static string? CleanTitle(string? raw, Uri url)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            var title = string.Join(' ', WebUtility.HtmlDecode(raw).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();

            return title.Length is > 0 and <= MaxTitleLength && NamesTheService(title, url) ? title : null;
        }

        /// <summary>
        /// Whether a page's own words say anything about the service beyond what its address already
        /// says. An endpoint whose page carries no real name is better shown by that address than by a
        /// page that did not name itself, and the address is the one name a card cannot be without.
        /// </summary>
        static bool NamesTheService(string title, Uri url) =>
            title.Any(char.IsLetter) &&
            !RepeatsTheEndpoint(title, url) &&
            !IsServerPlaceholderText(title);

        /// <summary>
        /// A page that titles itself with the address it answers on (which is what the card is keyed by
        /// and what its url says) repeats itself rather than naming anything.
        /// </summary>
        static bool RepeatsTheEndpoint(string title, Uri url) =>
            string.Equals(title, url.Authority, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(title, url.Host, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The words of an HTTP answer rather than the name of a service. A status page leads with the
        /// code it answers with, and the words after it are the server's reason phrase - so the code is
        /// dropped and what remains is read as a name: '404 Not Found' is the server speaking, while
        /// '389 Directory Server' is a service with a number in its name.
        /// </summary>
        static bool IsServerPlaceholderText(string title)
        {
            var name = CreateStatusCodeRegex().Replace(title, string.Empty).TrimStart();

            return name.Length > 0 && ServerPhrases.Any(phrase => StartsTheName(name, phrase));
        }

        /// <summary>
        /// Whether a phrase is what the name <em>starts</em> with, as a whole word: the page's leading
        /// words are then the server's, not the service's. A service whose real name merely contains one
        /// of those words ('Home Assistant - Not Found') keeps it.
        /// </summary>
        static bool StartsTheName(string name, string phrase) =>
            name.StartsWith(phrase, StringComparison.OrdinalIgnoreCase) &&
            (name.Length == phrase.Length || !char.IsLetterOrDigit(name[phrase.Length]));

        /// <summary>
        /// What a web server says about itself where nothing is configured, or about a request it refused,
        /// or the word a generator leaves where an author left the title blank - the text a LAN scan reads
        /// at an endpoint that speaks HTTP and hosts no application. Kept to phrases that are a server
        /// talking: a word a real product might call itself ('Home', 'Panel') is not in this list, because
        /// such a name does name the service.
        /// </summary>
        static readonly string[] ServerPhrases =
        [
            "not found", "page not found", "bad request", "unauthorized", "forbidden", "method not allowed",
            "request timeout", "internal server error", "not implemented", "bad gateway", "service unavailable",
            "gateway timeout", "index of", "directory listing", "welcome to nginx", "welcome to httpd",
            "apache2 ubuntu default page", "apache2 debian default page", "apache http server test page",
            "test page for the apache", "it works", "default page", "this is the default web page",
            "no title", "untitled", "unnamed", "undefined",
        ];

        async Task<string?> ResolveIconAsync(string html, Uri pageUrl, CancellationToken cancellationToken)
        {
            foreach (Match link in CreateLinkTagRegex().Matches(html))
            {
                var tag = link.Value;

                if (CreateRelAttributeRegex().Match(tag) is not { Success: true } rel)
                    continue;

                var relValue = rel.Groups[1].Value.Trim().ToUpperInvariant();

                if (relValue is not ("ICON" or "APPLE-TOUCH-ICON" or "SHORTCUT ICON" or "MASK-ICON"))
                    continue;

                if (CreateHrefAttributeRegex().Match(tag) is not { Success: true } href)
                    continue;

                var iconUrl = new Uri(pageUrl, href.Groups[1].Value);

                if (await TryFetchIconAsync(iconUrl, cancellationToken) is { } dataUri)
                    return dataUri;
            }

            // Fall back to the conventional location.
            return await TryFetchIconAsync(new Uri(pageUrl, "favicon.ico"), cancellationToken);
        }

        async Task<string?> TryFetchIconAsync(Uri iconUrl, CancellationToken cancellationToken)
        {
            try
            {
                using var response = await http.GetAsync(iconUrl, cancellationToken);

                if (!response.IsSuccessStatusCode)
                    return null;

                var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);

                if (bytes.Length is 0 or > MaxIconBytes)
                    return null;

                var mediaType = response.Content.Headers.ContentType?.MediaType ?? "image/x-icon";

                return $"data:{NormalizeMediaType(mediaType)};base64,{Convert.ToBase64String(bytes)}";
            }
#pragma warning disable CA1031 // Fetching the favicon is best-effort; any failure means no icon.
            catch
            {
                return null;
            }
#pragma warning restore CA1031
        }

        static string NormalizeMediaType(string mediaType) => mediaType.ToUpperInvariant() switch
        {
            "IMAGE/SVG+XML" => "image/svg+xml",
            "IMAGE/PNG" => "image/png",
            "IMAGE/JPEG" or "IMAGE/JPG" => "image/jpeg",
            "IMAGE/GIF" => "image/gif",
            "IMAGE/WEBP" => "image/webp",
            _ => "image/x-icon",
        };
    }
}
