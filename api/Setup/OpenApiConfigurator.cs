using DockerUI.Api.Features.Auth;
using DockerUI.Api.Features.Auth.Endpoints;
using DockerUI.Api.Features.Health;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace DockerUI.Api.Setup;

/// <summary>
/// The description of this API for a caller that is not the dashboard: a script, an agent tool, a
/// monitoring system. It is generated from the endpoints themselves rather than written beside them, so it
/// cannot describe a route the app does not have - and it is served under the API prefix, which is what
/// puts it behind the same session rule as every route it describes (the document is a map of what a caller
/// can change, so on a LAN it is not free metadata).
/// </summary>
internal static class OpenApiConfigurator
{
    /// <summary>
    /// The route the document is served on. Under <see cref="EndpointsMapper.BasePathPrefix"/> on purpose:
    /// the fallback policy that guards every other API route guards this one too, and a path under that
    /// prefix is answered as an API route - both of which is what a client probing for the document expects.
    /// </summary>
    public const string DocumentPath = EndpointsMapper.BasePathPrefix + "/openapi.json";

    const string DocumentTitle = "Docker UI";

    /// <summary>The name this document files the session cookie under, in its own components.</summary>
    const string SessionSchemeId = "session";

    /// <summary>
    /// The calls answered without a session, spelled as the endpoints that own them spell their own paths.
    /// Everything else is guarded by the fallback policy (Program), and that policy is not anything an endpoint
    /// declares, so the document has to say it - and this is the one list of the exceptions, the same endpoints
    /// that mark themselves <c>AllowAnonymous</c>. The health probes are in it although this build's document
    /// does not describe them: they are the same exception, and a probe is the caller that can never sign in.
    /// </summary>
    static readonly string[] AnonymousPaths =
    [
        $"/{HealthEndpoints.LivePath}",
        $"/{HealthEndpoints.ReadyPath}",
        $"{EndpointsMapper.AuthPath}/{LoginEndpoint.Path}",
        $"{EndpointsMapper.AuthPath}/{GetMeEndpoint.Path}",
    ];

    /// <summary>
    /// What a caller must know before it reads a single path: how a card is addressed, what an error looks
    /// like, and which calls need the session. This is the same text the API reference gives a person, and
    /// the two agree because both describe the same rules.
    /// </summary>
    static string Description => $"""
        The API of a self-hosted dashboard for Docker Compose stacks and Kubernetes workloads.

        A card is addressed by its **card key** in the `app` query parameter, never in a path segment - a
        key contains `:` and `/`, and a name may be repeated. The grammar is `Docker:<project>`,
        `Docker:<project>:<service>`, `Docker:Container:<name>`, `Kubernetes:<namespace>:<Kind>:<name>`,
        `Shortcut:<name>` and `Lan:<host>:<port>`. A card's `name` and `displayName` are display values and
        may collide; nothing is looked up by a bare name.

        Every error is an RFC 9457 `application/problem+json` document, with the explanation a person can
        act on in `detail`. A path under `/api` that no endpoint owns is answered the same way, not with
        the dashboard's page.

        A card's settings verb reads its body as a JSON merge patch (RFC 7386): a member the request leaves
        out is untouched, a value writes one, and `null` removes one - which is how a card goes back to what
        its runtime resolves.

        Signing in is a cookie session: `POST /{EndpointsMapper.AuthPath}/login` sets it, and when the dashboard
        is configured with a password every call here needs one. The calls answered without it are the sign-in
        call itself, the auth status a page reads before signing in, and the two health probes - a probe cannot
        sign in, and a dashboard that asks its people for a password would otherwise be reported unhealthy by
        its own healthcheck. Each operation says which of the two it is.
        """;

    public static IServiceCollection AddOpenApiDocument(this IServiceCollection services)
    {
        services.AddOpenApi(document =>
        {
            document.AddDocumentTransformer(DescribeDocument);
            document.AddOperationTransformer(DescribeSecurity);
        });

        return services;
    }

    /// <summary>
    /// Names the document after the build that serves it - the same string the dashboard's own menu reports,
    /// so a client and an operator read one version, not two - and describes the session cookie the login
    /// endpoint hands back.
    /// </summary>
    static Task DescribeDocument(OpenApiDocument openApiDocument, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        openApiDocument.Info = new OpenApiInfo
        {
            Title = DocumentTitle,
            Version = ProductVersion.Value,
            Description = Description,
        };

        //Added to whatever the generated document already carries: the schemas of the response types live in
        //the same components block, and replacing it would drop them.
        var components = openApiDocument.Components ?? new OpenApiComponents();
        var schemes = components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        schemes[SessionSchemeId] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Cookie,
            Name = SessionCookie.Name,
            Description = $"The session cookie set by POST /{EndpointsMapper.AuthPath}/login. Ignored while the dashboard is configured with no password.",
        };
        openApiDocument.Components = components;

        return Task.CompletedTask;
    }

    /// <summary>
    /// Says which calls need the session. This is the one thing the generated routes cannot know on their own:
    /// the requirement comes from the fallback policy, not from anything an endpoint declares, so every operation
    /// but the exceptions in <see cref="AnonymousPaths"/> is described as needing the session.
    /// </summary>
    static Task DescribeSecurity(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        if (IsAnonymous(context.Description.RelativePath))
            return Task.CompletedTask;

        operation.Security ??= [];
        operation.Security.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference(SessionSchemeId, context.Document)] = [],
        });

        return Task.CompletedTask;
    }

    /// <summary>Whether this route is one of the calls that answered its own authorization.</summary>
    static bool IsAnonymous(string? relativePath) =>
        relativePath is not null &&
        AnonymousPaths.Any(path => string.Equals(relativePath.Trim('/'), path.Trim('/'), StringComparison.OrdinalIgnoreCase));
}
