namespace DockerUI.Api.Exceptions
{
    /// <summary>
    /// Thrown when a request comes under the API's own prefix but no endpoint answers it, which is a
    /// missing resource rather than a page. The path is what the caller asked for, because that is the
    /// thing to correct; the request method is left out, since an unmapped path is unmapped for every verb.
    /// </summary>
    internal sealed class ApiRouteNotFoundException(string path)
        : NotFoundException($"The API route '{path}' was not found.")
    {
    }
}
