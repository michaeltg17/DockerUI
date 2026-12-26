using DockerUI.Api.Features.Apps;
using DockerUI.Api.Features.Apps.Background;
using DockerUI.Api.Features.Apps.Icons;
using DockerUI.Api.Features.Apps.Runtime;
using DockerUI.Api.Features.Auth;
using DockerUI.Api.Features.Health;
using DockerUI.Api.Features.Lan;
using DockerUI.Api.Features.Settings;
using DockerUI.Api.Features.Shortcuts;
using DockerUI.Api.Settings;
using DockerUI.Api.Setup;
using Docker.DotNet;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Serilog;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DockerUI.Api;

internal static class Program
{
    public static int Main(string[] args)
    {
        //The password commands answer and exit. Handling them before the host is built keeps the
        //value the caller asked for the only thing on stdout - a host that started first would
        //print its startup banner over it, and would fail on a missing Docker socket for a
        //command that needs neither the socket nor the settings file.
        if (PasswordCommands.IsRequested(args))
            return PasswordCommands.Run(args);

        var app = WebApplication
            .CreateBuilder(args)
            .AddDependencies()
            .Build()
            .Configure();

        app.Run();
        return 0;
    }

    public static WebApplicationBuilder AddDependencies(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);

        //The web host registers the root configuration as IConfiguration; expose the root
        //explicitly so the app-state monitor can call Reload() on settings-file edits.
        builder.Services.AddSingleton(sp => (IConfigurationRoot)sp.GetRequiredService<IConfiguration>());

        builder.AddSerilog();

        builder.Services.AddSettingsDependencies();

        //The directory this deployment keeps its own files in - the session key ring and the app
        //state - chosen once here from 'DockerUI:DataPath' and registered, so every writer agrees
        //on it. A state directory that cannot be written fails the boot naming the path, like the
        //settings file and the credential file do.
        var stateLocation = AppStateLocation.Resolve(builder.Configuration, builder.Environment.ContentRootPath);
        builder.Services.AddSingleton(stateLocation);

        //Fail the boot, not the first save: an unwritable settings mount is a
        //deployment error the operator must fix, and the raw exception lands in the
        //container log where the e2e suite can see it. The scratch directory a save
        //writes into is the state directory, already proven above.
        AppSettingsStore.EnsureWritable(builder.Environment.ContentRootPath);

        builder.Services
            .AddRuntimeDependencies(builder.Configuration.GetSection(DockerUISettings.Section))
            .AddAppsDependencies()
            .AddLanDependencies()
            .AddAuthDependencies(
                builder.Configuration.GetSection(DockerUISettings.Section).GetSection(nameof(DockerUISettings.Auth)),
                stateLocation.DirectoryName);

        builder.Services.AddSignalR();

        //Keep the hub payload shape identical to the HTTP endpoints (camelCase, enums as strings)
        builder.Services.Configure<JsonHubProtocolOptions>(options =>
            options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddHealthCheckDependencies();
        builder.Services.AddProblemDetails();

        //The API described for a caller that is not the dashboard, built from the routes themselves. The
        //document is served under the API prefix (EndpointsMapper), which is what puts it behind the same
        //session rule as the routes it describes.
        builder.Services.AddOpenApiDocument();

        //Compress the responses (the built app's few hundred kilobytes of javascript
        //mostly): a self-hosted dashboard is often reached over a slow link, and the
        //first load pays the full transfer otherwise.
        builder.Services.AddResponseCompression(options =>
        {
            //Brotli wins on ratio and gzip on compatibility; every modern browser takes
            //either, so list the better one first.
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
        });

        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));

        return builder;
    }

    /// <summary>
    /// Registers the container runtime backend the dashboard is bound to, chosen once at
    /// boot from 'DockerUI:Backend' (a change requires a restart): the Docker daemon
    /// client plus the docker runtime, or the Kubernetes client plus the kubernetes
    /// runtime. The clients are created eagerly: a missing or invalid connection is a
    /// deployment error that must fail the boot, not the first app list.
    /// </summary>
    public static IServiceCollection AddRuntimeDependencies(this IServiceCollection services, IConfigurationSection section)
    {
        ArgumentNullException.ThrowIfNull(section);

        var backend = section[nameof(DockerUISettings.Backend)];

        if (string.Equals(backend, DockerUISettings.BackendKubernetes, StringComparison.Ordinal))
        {
            //The client is a registered singleton, so the container owns its lifetime
            //and disposes it at shutdown (CA2000 not applicable).
#pragma warning disable CA2000
            var kubernetes = KubeClientProvider.Create(section.GetSection(nameof(DockerUISettings.Kubernetes)).Get<KubernetesSettings>());
            services.AddSingleton(kubernetes);
#pragma warning restore CA2000

            services.AddSingleton<IAppRuntime, KubernetesAppRuntime>();
        }
        else
        {
            AddDockerClient(services, section);
            services.AddSingleton<IAppRuntime, DockerAppRuntime>();
        }

        return services;
    }

    public static IServiceCollection AddDockerClient(this IServiceCollection services, IConfigurationSection section)
    {
        ArgumentNullException.ThrowIfNull(section);

        var socketPath = section[nameof(DockerUISettings.DockerSocketPath)];

        if (string.IsNullOrWhiteSpace(socketPath))
            throw new InvalidOperationException("The 'DockerUI:DockerSocketPath' setting must be configured.");

        const string WindowsPipePrefix = @"\\.\pipe\";

        var endpoint = socketPath.StartsWith(WindowsPipePrefix, StringComparison.Ordinal)
            ? new Uri($"npipe://./pipe/{socketPath[WindowsPipePrefix.Length..].Replace('\\', '/')}")
            : new Uri($"unix://{socketPath}");

        //The client keeps using the configuration and credentials for its whole lifetime,
        //so they must outlive this method (CA2000 not applicable).
#pragma warning disable CA2000
        var client = new DockerClientConfiguration(
                endpoint,
                new AnonymousCredentials(),
                TimeSpan.FromSeconds(60),
                TimeSpan.FromSeconds(5),
                new Dictionary<string, string>())
            .CreateClient(new Version(1, 40));
#pragma warning restore CA2000

        services.AddSingleton(client);
        services.AddSingleton(client.Containers);
        services.AddSingleton(client.System);

        return services;
    }

    public static IServiceCollection AddSettingsDependencies(this IServiceCollection services)
    {
        services
            .AddOptionsWithValidateOnStart<DockerUISettings>()
            .BindConfiguration(DockerUISettings.Section);

        services.AddSingleton<IValidateOptions<DockerUISettings>, DockerUISettingsValidator>();

        //The single writer of appsettings.json; the feature stores build on it.
        services.AddSingleton<AppSettingsStore>();

        //The single writer of appstate.json - what the dashboard observed (the card baseline, a
        //kubernetes workload's previous size, a pod's spec). Kept apart from the settings store on
        //purpose: settings are what the operator chose, and that file stays reviewable in git.
        services.AddSingleton<AppStateStore>();

        return services;
    }

    public static IServiceCollection AddAppsDependencies(this IServiceCollection services)
    {
        //Live icon mappings come from 'DockerUI:Icons' and are merged per request in AppCatalog;
        //only the built-in catalog (embedded in the assembly) is registered here.
        services.AddSingleton<IAppIconCatalog>(sp =>
            new AppIconCatalog(IconMappingLoader.LoadBuiltIn(), sp.GetRequiredService<ILogger<AppIconCatalog>>()));
        services.AddSingleton<ShortcutStore>();
        services.AddSingleton<ShortcutService>();
        services.AddSingleton<SettingsStore>();

        services.AddSingleton<AppBaseUrlTracker>();
        services.AddSingleton<AppService>();
        services.AddSingleton<AppStateMonitor>();
        services.AddSingleton<IAppStateMonitor>(sp => sp.GetRequiredService<AppStateMonitor>());
        services.AddHostedService(sp => sp.GetRequiredService<AppStateMonitor>());

        return services;
    }

    public static IServiceCollection AddLanDependencies(this IServiceCollection services)
    {
        services.AddSingleton<LanScanner>();
        services.AddHttpClient<LanEnricher>(client => client.Timeout = TimeSpan.FromSeconds(8));
        services.AddSingleton<LanService>();

        return services;
    }

    /// <summary>
    /// Registers the dashboard's authentication: the credential the deployment supplies (read once
    /// here, held in memory, never written), the session cookie that proves a sign-in, and the
    /// rate-limit policy that caps sign-in attempts. The credential is loaded from
    /// <paramref name="authSection"/> rather than from the bound options because it is a file, not a
    /// setting - the settings file is git-tracked and the credential must not be.
    /// </summary>
    public static IServiceCollection AddAuthDependencies(this IServiceCollection services, IConfigurationSection authSection, string stateDirectory)
    {
        ArgumentNullException.ThrowIfNull(authSection);
        ArgumentNullException.ThrowIfNull(stateDirectory);

        services
            .AddAuthentication()
            .AddCookie(options =>
            {
                // The session's lifetime is decided at sign-in from the live settings;
                // the options below are static for the whole request pipeline.
                options.Cookie.Name = SessionCookie.Name;
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.SlidingExpiration = true;
                options.LoginPath = "/";

                // A challenge reaches these two events in different situations: no session at all
                // ('OnRedirectToLogin') and a session that no longer counts because the credential
                // behind it was rotated ('OnRedirectToAccessDenied' - the principal is authenticated,
                // only not current). Both must answer the same way. The default of the second is a 302
                // to '/Account/AccessDenied', which a fetch client follows into the SPA document and
                // would read as a successful answer, and which is what the first credential-rotation
                // test caught.
                options.Events.OnRedirectToLogin = DeclineSignIn;
                options.Events.OnRedirectToAccessDenied = DeclineSignIn;
            });

        // The FallbackPolicy protects every endpoint (API and hub): it accepts any request while the
        // auth mode is 'Open' and requires a current session while it is 'Password'. The SPA fallback
        // (which serves the login page) and the sign-in endpoints mark themselves AllowAnonymous.
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder()
                .AddRequirements(new PasswordRequiredRequirement())
                .Build());

        services.AddSingleton<IAuthorizationHandler, PasswordRequiredHandler>();

        // Built on first use, and forced during Configure below: reading the credential is a boot
        // action, and a failure there is a deployment error the operator must fix.
        services.AddSingleton(sp => CredentialProvider.Load(authSection, stateDirectory, sp.GetRequiredService<ILogger<CredentialProvider>>()));
        services.AddSingleton<AuthService>();

        // The cookie's signature comes from this deployment's data-protection keys, and they live in
        // the state directory next to the session signing key. Without them every restart signs
        // everyone out, and the session's credential fingerprint could never tell a rotated
        // credential apart from a restarted process - which is the one thing it is there for.
        // The directory itself is created during Configure, before the first request can need it.
        services.PersistSessionKeys(stateDirectory);

        // A password-only login is a brute-force target, so the sign-in route caps
        // attempts per client; every other endpoint stays unlimited. The policy reads
        // its limits from the hot-reloaded auth settings at request time.
        services.AddRateLimiter();
        services.AddSingleton<IConfigureOptions<RateLimiterOptions>, LoginRateLimiterPolicy>();

        return services;
    }

    /// <summary>
    /// Answers a sign-in challenge with the API's 401 problem document instead of a redirect: the SPA
    /// shows the login page from that status, and its fetch clients cannot follow a redirect to a
    /// different content type. A non-API path is left at the bare 401 the
    /// <see cref="UnauthorizedProblemConfigurator"/> turns into the same document, which is what the
    /// dashboard's pages expect when their data call is refused.
    /// </summary>
    static Task DeclineSignIn(RedirectContext<CookieAuthenticationOptions> context) =>
        context.Request.Path.StartsWithSegments(EndpointsMapper.BasePathPrefix, StringComparison.Ordinal)
            ? UnauthorizedResponse.Problem(UnauthorizedResponse.NotSignedInDetail)
                .ExecuteAsync(context.HttpContext)
            : Task.CompletedTask;

    public static IServiceCollection AddHealthCheckDependencies(this IServiceCollection services)
    {
        services
            .AddHealthChecks()
            .AddCheck<RuntimeHealthCheck>("runtime");

        return services;
    }

    public static WebApplicationBuilder AddSerilog(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Host.UseSerilog((context, services, configuration) =>
            configuration
                .ReadFrom.Configuration(context.Configuration)
                .ReadFrom.Services(services)
                .Enrich.FromLogContext()
                .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
                .WriteTo.Console(formatProvider: CultureInfo.InvariantCulture));

        return builder;
    }

    /// <summary>
    /// The built assets' path (the Vite output, content-hashed file names) and the
    /// cache directive for it: a hashed name never changes under itself, so the
    /// browser can keep it for a year without revalidation.
    /// </summary>
    const string AssetsPath = "/assets";
    const string ImmutableCacheControl = "public, max-age=31536000, immutable";

    public static WebApplication Configure(this WebApplication app)
    {
        //Exception handler middleware first to catch exceptions. Authentication runs on
        //every request; rate limiting sits in front of the endpoints so the sign-in route
        //caps attempts per client; response compression wraps every body (the app's
        //assets above all); static files are served before authorization so the app's
        //assets load without a session; the FallbackPolicy then guards the endpoints,
        //and its bare 401s become problem documents afterwards.
        app.AddExceptionHandlerMiddleware()
            .UseAuthentication()
            .UseRateLimiter()
            .UseResponseCompression()
            .UseStaticFiles(new StaticFileOptions
            {
                OnPrepareResponse = context =>
                {
                    if (context.Context.Request.Path.StartsWithSegments(AssetsPath, StringComparison.OrdinalIgnoreCase))
                        context.Context.Response.Headers.CacheControl = ImmutableCacheControl;
                },
            })
            .UseAuthorization()
            .UseUnauthorizedProblem();

        //Built before anything can ask for a session cookie: the data-protection key ring is created
        //on the first sign-in, and a state directory that will not take a key should fail the boot
        //with the path named, like the settings file and the credential file do. The repository
        //only logs a key it could not store, so this is the one place that can refuse it.
        DataProtectionConfigurator.EnsureKeyRingWritable(app.Services.GetRequiredService<AppStateLocation>().DirectoryName);

        //Built here, eagerly, like the Docker client is built in AddRuntimeDependencies: a dashboard
        //that asks for a password but cannot read the credential file is a deployment error, and it
        //has to fail the boot with the path named in the log rather than answer the first sign-in
        //with a 401 the operator would have to diagnose from the browser.
        _ = app.Services.GetRequiredService<CredentialProvider>();

        app.MapEndpoints();

        //SPA fallback: any route no endpoint matches serves the React app's own document
        app.UseSpaFallback();

        return app;
    }

    public static IApplicationBuilder AddExceptionHandlerMiddleware(this WebApplication app)
    {
        return app.ConfigureExceptionHandler().UseStatusCodePages();
    }
}
