using DockerUI.Api.Exceptions;

namespace DockerUI.Api.Setup
{
    /// <summary>
    /// Serves the built React app for any route no endpoint matched, exactly as the UI build
    /// wrote it: the document it returns carries no per-deployment value, so the fallback is a
    /// static file and nothing about it has to be resolved to answer a page.
    /// A route under the API prefix is the one thing it does not serve: that is a
    /// missing resource, answered as a problem document.
    /// </summary>
    internal static class SpaFallbackConfigurator
    {
        const string IndexFileName = "index.html";
        const string HtmlContentType = "text/html; charset=utf-8";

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

                //Results.File rather than reading the text: the file is not rewritten on the way
                //out, so it keeps the validators (ETag, Last-Modified) a browser needs to ask for
                //a newer build instead of being told not to cache it.
                await Results.File(indexPath, HtmlContentType).ExecuteAsync(httpContext);
            }).AllowAnonymous();

            return app;
        }
    }
}
