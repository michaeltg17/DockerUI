using Microsoft.Extensions.Options;
using System.Net;
using Api.Exceptions;
using Api.Settings;

namespace Api.Setup
{
    /// <summary>
    /// Serves the built React app for any route no endpoint matched, injecting the
    /// configured dashboard name into the document title so a page refresh never
    /// flashes the static default title before the SPA has loaded its settings.
    /// A route under the API prefix is the one thing it does not serve: that is a
    /// missing resource, answered as a problem document.
    /// </summary>
    internal static class SpaFallbackConfigurator
    {
        const string IndexFileName = "index.html";
        const string TitleOpenTag = "<title>";
        const string TitleCloseTag = "</title>";
        const string HtmlContentType = "text/html; charset=utf-8";
        const string NoCache = "no-cache";

        public static WebApplication UseSpaFallback(this WebApplication app)
        {
            //AllowAnonymous: the fallback is an endpoint, so without it the FallbackPolicy
            //would 401 the login page (the fallback's document; its static assets are served
            //earlier by UseStaticFiles).
            app.MapFallback(async httpContext =>
            {
                //A path under the API prefix that no endpoint matched is a missing resource, not a
                //page. The SPA would answer it with index.html and a 200, which reads like an answer
                //to anything that is not the UI: a script, an agent, an orchestrator probing a path
                //it typed wrong. The exception handler writes the same RFC 9457 document every other
                //404 in this API writes.
                if (httpContext.Request.Path.StartsWithSegments(EndpointsMapper.BasePathPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new ApiRouteNotFoundException(httpContext.Request.Path.ToString());

                var webRootPath = app.Environment.WebRootPath;
                var indexPath = webRootPath is null ? null : Path.Combine(webRootPath, IndexFileName);

                if (indexPath is null || !File.Exists(indexPath))
                {
                    httpContext.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                var settings = httpContext.RequestServices
                    .GetRequiredService<IOptionsMonitor<DockerUISettings>>()
                    .CurrentValue;
                var html = await File.ReadAllTextAsync(indexPath, httpContext.RequestAborted);

                httpContext.Response.ContentType = HtmlContentType;

                //The document embeds the dashboard name, so a cached copy must never
                //be served after the name changes.
                httpContext.Response.Headers.CacheControl = NoCache;
                await httpContext.Response.WriteAsync(WithDashboardTitle(html, settings), httpContext.RequestAborted);
            }).AllowAnonymous();

            return app;
        }

        static string WithDashboardTitle(string html, DockerUISettings settings)
        {
            var openTag = html.IndexOf(TitleOpenTag, StringComparison.Ordinal);
            var closeTag = openTag < 0 ? -1 : html.IndexOf(TitleCloseTag, openTag, StringComparison.Ordinal);

            if (openTag < 0 || closeTag < 0)
                return html;

            var name = string.IsNullOrWhiteSpace(settings.Name)
                ? DockerUISettings.DefaultName
                : settings.Name;

            return html[..openTag] + TitleOpenTag + WebUtility.HtmlEncode(name) + html[closeTag..];
        }
    }
}
