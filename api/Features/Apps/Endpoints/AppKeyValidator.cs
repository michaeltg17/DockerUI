using DockerUI.Api.Domain;

namespace DockerUI.Api.Features.Apps.Endpoints
{
    /// <summary>
    /// Rejects a card key that cannot name a card. Keys arrive as a query value (never a
    /// route segment), so nothing about a name's characters is restricted here — a shortcut
    /// name may contain a slash or a colon — but an empty value or a path-traversal marker
    /// is not a card, and neither is a bare app name: this build addresses cards by key, and
    /// a caller that sends 'web-stack' gets the grammar back rather than a bare 404.
    /// </summary>
    internal static class AppKeyValidator
    {
        public static void Validate(string appKey)
        {
            if (string.IsNullOrWhiteSpace(appKey) || appKey.Contains("..", StringComparison.Ordinal))
                throw new BadHttpRequestException($"Invalid app '{appKey}'.");

            if (!AppKey.IsQualified(appKey))
                throw new BadHttpRequestException(
                    $"The 'app' value '{appKey}' is an app name, not a card key. Address a card by its key: " +
                    $"'{AppKey.DockerProject("<project>")}' for a stack, " +
                    $"'{AppKey.DockerPart("<project>", "<service>")}' for a service split out of one, " +
                    $"'{AppKey.DockerContainer("<container>")}' for a container with no project, " +
                    $"'{AppKey.Kubernetes("<namespace>", "<kind>", "<name>")}' for a workload or pod, " +
                    $"'{AppKey.Shortcut("<name>")}' or '{AppKey.Lan("<host>", 80)}' for a saved or discovered service.");

            if (!AppKey.IsCardKey(appKey))
                throw new BadHttpRequestException(
                    $"Invalid card key '{appKey}'. A card key must follow: {AppKey.Grammar}.");
        }
    }
}
