using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;

namespace Api.Features.Lan
{
    /// <summary>
    /// What was learned about a service by opening it: its best page name, a favicon as a data URI, and
    /// whether the endpoint answered HTTP at all.
    /// </summary>
    /// <remarks>
    /// Whether the endpoint spoke HTTP is the only thing that separates a service a dashboard opens from
    /// a socket that answers on a port - a share, a shell, a database - and the scanner's list puts
    /// those in a section of their own. It is decided by this: an answer with any status code, or a
    /// certificate this process does not trust, is an HTTP answer; nothing answering, or not answering as
    /// HTTP, is not.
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
                var title = ExtractTitle(html);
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
        /// in order of how well it names the service rather than a page of it.
        /// </summary>
        static string? ExtractTitle(string html)
            => CleanTitle(CreateTitleRegex().Match(html).Groups[1].Value)
            ?? MetaContent(html, "og:title")
            ?? MetaContent(html, "twitter:title")
            ?? MetaContent(html, "application-name")
            ?? CleanTitle(CreateTagsRegex().Replace(CreateH1Regex().Match(html).Groups[1].Value, string.Empty))
            ?? MetaContent(html, "og:site_name");

        static string? MetaContent(string html, string name)
        {
            foreach (Match tag in CreateMetaTagRegex().Matches(html))
            {
                var attribute = CreateMetaNameRegex().Match(tag.Value);

                if (!attribute.Success ||
                    !string.Equals(attribute.Groups[1].Value.Trim(), name, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (CleanTitle(CreateMetaContentRegex().Match(tag.Value).Groups[1].Value) is { } content)
                    return content;
            }

            return null;
        }

        /// <summary>Decodes entities, collapses whitespace, and keeps only usable titles.</summary>
        static string? CleanTitle(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            var title = string.Join(' ', WebUtility.HtmlDecode(raw).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();

            return title.Length is > 0 and <= MaxTitleLength ? title : null;
        }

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
