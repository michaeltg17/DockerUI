using Microsoft.Extensions.Options;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Api.Settings
{
    /// <summary>Instantiated by DI as <see cref="IValidateOptions{TOptions}"/>; the analyzer cannot see that.</summary>
    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Registered in the dependency container.")]
    internal sealed partial class DockerUISettingsValidator(IConfiguration configuration) : IValidateOptions<DockerUISettings>
    {
        /// <summary>The highest valid icon hue: hues are whole degrees of the 360-degree color wheel.</summary>
        const int MaxIconHue = 359;

        /// <summary>A valid namespace name (DNS-1123 label), e.g. 'default' or 'kube-system'.</summary>
        [GeneratedRegex("^[a-z0-9]([-a-z0-9]*[a-z0-9])?$", RegexOptions.CultureInvariant)]
        private static partial Regex NamespaceNameRegex();

        /// <summary>Whether the value is a valid icon hue: absent, or within [0, MaxIconHue].</summary>
        static bool IsValidIconHue(int? color) => color is null or (>= 0 and <= MaxIconHue);

        public ValidateOptionsResult Validate(string? name, DockerUISettings settings)
        {
            var validationErrors = new List<string>();

            var backend = string.IsNullOrWhiteSpace(settings.Backend)
                ? DockerUISettings.BackendDocker
                : settings.Backend;

            if (backend is not (DockerUISettings.BackendDocker or DockerUISettings.BackendKubernetes))
                validationErrors.Add($"The '{nameof(DockerUISettings.Backend)}' setting must be '{DockerUISettings.BackendDocker}' or '{DockerUISettings.BackendKubernetes}'");

            if (backend == DockerUISettings.BackendDocker &&
                string.IsNullOrWhiteSpace(settings.DockerSocketPath))
            {
                validationErrors.Add($"The '{nameof(DockerUISettings.DockerSocketPath)}' setting is required");
            }

            if (settings.Kubernetes is { } kubernetes)
            {
                if (!string.IsNullOrWhiteSpace(kubernetes.Namespace) &&
                    !NamespaceNameRegex().IsMatch(kubernetes.Namespace))
                {
                    validationErrors.Add($"The '{nameof(DockerUISettings.Kubernetes)}:{nameof(KubernetesSettings.Namespace)}' setting must be a namespace name, e.g. 'default'");
                }
            }

            if (settings.PollIntervalSeconds < 1)
                validationErrors.Add($"The '{nameof(DockerUISettings.PollIntervalSeconds)}' setting must be at least 1");

            if (!string.IsNullOrWhiteSpace(settings.BaseUrl) &&
                !Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out _))
            {
                validationErrors.Add($"The '{nameof(DockerUISettings.BaseUrl)}' setting must be an absolute URL, e.g. 'http://192.168.1.46:5000'");
            }

            if (settings.Lan is { } lan)
            {
                if (!string.IsNullOrWhiteSpace(lan.Subnet) &&
                    !System.Net.IPNetwork.TryParse(lan.Subnet, out _))
                {
                    validationErrors.Add($"The '{nameof(DockerUISettings.Lan)}:{nameof(LanSettings.Subnet)}' setting must be a CIDR range, e.g. '192.168.1.0/24'");
                }

                if (lan.ProbeTimeoutMs < 50)
                    validationErrors.Add($"The '{nameof(DockerUISettings.Lan)}:{nameof(LanSettings.ProbeTimeoutMs)}' setting must be at least 50");

                foreach (var port in lan.Ports)
                {
                    if (port is < 1 or > 65535)
                        validationErrors.Add($"The '{nameof(DockerUISettings.Lan)}:{nameof(LanSettings.Ports)}' entry '{port}' must be between 1 and 65535");
                }
            }

            if (settings.AppSplits is { } appSplits)
            {
                foreach (var (project, services) in appSplits)
                {
                    if (string.IsNullOrWhiteSpace(project))
                        validationErrors.Add($"The '{nameof(DockerUISettings.AppSplits)}' section must be keyed by project name");

                    foreach (var service in services)
                    {
                        if (string.IsNullOrWhiteSpace(service))
                            validationErrors.Add($"The '{nameof(DockerUISettings.AppSplits)}:{project}' list must not contain empty service names");
                    }
                }
            }

            if (settings.Apps is { } appOverrides)
            {
                foreach (var (appName, appSettings) in appOverrides)
                {
                    if (!IsValidIconHue(appSettings.Color))
                        validationErrors.Add($"The '{nameof(DockerUISettings.Apps)}:{appName}:{nameof(AppUserSettings.Color)}' setting must be between 0 and {MaxIconHue}");
                }
            }

            if (settings.KnownApps is { } knownApps)
            {
                foreach (var appName in knownApps)
                {
                    if (string.IsNullOrWhiteSpace(appName))
                        validationErrors.Add($"The '{nameof(DockerUISettings.KnownApps)}' list must not contain empty app names");
                }
            }

            // The auth rules run against the defaults as well as against a written section: a missing
            // 'Auth' section is the closed default, and saying so is the point of fail-closed.
            validationErrors.AddRange(ValidateAuth(settings.Auth ?? new AuthSettings()));

            if (settings.Auth is { } auth)
            {
                if (auth.SessionLifetimeDays is < 1 or > AuthSettings.MaximumSessionLifetimeDays)
                    validationErrors.Add($"The '{nameof(DockerUISettings.Auth)}:{nameof(AuthSettings.SessionLifetimeDays)}' setting must be between 1 and {AuthSettings.MaximumSessionLifetimeDays}");

                if (auth.MaxLoginAttemptsPerWindow < 1)
                    validationErrors.Add($"The '{nameof(DockerUISettings.Auth)}:{nameof(AuthSettings.MaxLoginAttemptsPerWindow)}' setting must be at least 1");

                if (auth.LoginRateLimitWindowMinutes < 1)
                    validationErrors.Add($"The '{nameof(DockerUISettings.Auth)}:{nameof(AuthSettings.LoginRateLimitWindowMinutes)}' setting must be at least 1");
            }

            // The inline credential this build removed. Binding no longer sees it, so the only way to
            // tell an operator their deployment still carries it is to look at the configuration.
            // A literal is deliberate here: the point is to name a key nothing in the code binds any more.
            if (!string.IsNullOrWhiteSpace(configuration[RemovedAdminPasswordHashKey]))
            {
                validationErrors.Add(
                    $"The '{RemovedAdminPasswordHashKey}' setting is no longer read: the credential is a file the deployment " +
                    $"supplies, so that it stays out of git and out of the settings file the app may never write. Put the " +
                    $"Argon2id hash in '{nameof(DockerUISettings.Auth)}:{nameof(AuthSettings.AdminPasswordHashFile)}' or the " +
                    $"password in '{nameof(DockerUISettings.Auth)}:{nameof(AuthSettings.PasswordFile)}' (generate a hash with " +
                    $"'--hash-password'), and delete the old key.");
            }

            return validationErrors.Count > 0 ? ValidateOptionsResult.Fail(validationErrors) : ValidateOptionsResult.Success;
        }

        /// <summary>
        /// The rules that decide whether the 'Auth' section is self-consistent: the mode is a setting
        /// and never a consequence of a credential being present, and the two credential inputs are
        /// mutually exclusive. Shared with <see cref="Api.Features.Auth.CredentialProvider"/>'s load
        /// step so a boot failure and a validation failure say the same thing.
        /// </summary>
        public static IEnumerable<string> ValidateAuth(AuthSettings auth)
        {
            ArgumentNullException.ThrowIfNull(auth);

            var hasCredential = !string.IsNullOrWhiteSpace(auth.PasswordFile) ||
                !string.IsNullOrWhiteSpace(auth.AdminPasswordHashFile);

            if (auth.Mode == AuthMode.Open && hasCredential)
            {
                // Two knobs that disagree must not resolve silently: an 'Open' mode with a credential
                // named next to it is almost certainly a half-finished edit.
                yield return $"The '{AuthSetting(nameof(AuthSettings.Mode))}' setting is " +
                    $"'{nameof(AuthMode.Open)}' but a credential is supplied" +
                    (string.IsNullOrWhiteSpace(auth.PasswordFile) ? string.Empty : $" ('{AuthSetting(nameof(AuthSettings.PasswordFile))}')") +
                    (string.IsNullOrWhiteSpace(auth.AdminPasswordHashFile) ? string.Empty : $" ('{AuthSetting(nameof(AuthSettings.AdminPasswordHashFile))}')") +
                    $". Set the mode to '{nameof(AuthMode.Password)}' or remove the credential.";
            }

            if (auth.Mode != AuthMode.Open &&
                !string.IsNullOrWhiteSpace(auth.PasswordFile) &&
                !string.IsNullOrWhiteSpace(auth.AdminPasswordHashFile))
            {
                yield return $"The '{AuthSetting(nameof(AuthSettings.PasswordFile))}' and " +
                    $"'{AuthSetting(nameof(AuthSettings.AdminPasswordHashFile))}' settings are mutually " +
                    "exclusive: the first holds the password, the second its hash; supply one.";
            }

            if (auth.Mode == AuthMode.Password && !hasCredential)
            {
                // The default is deliberately the closed one: a missing or half-written Auth section
                // must not be an open door.
                yield return $"The '{AuthSetting(nameof(AuthSettings.Mode))}' setting is " +
                    $"'{nameof(AuthMode.Password)}' (the default) but no credential is supplied: set " +
                    $"'{AuthSetting(nameof(AuthSettings.PasswordFile))}' to a file holding the dashboard " +
                    $"password, or '{AuthSetting(nameof(AuthSettings.AdminPasswordHashFile))}' to a file " +
                    $"holding its Argon2id hash (generate one with '--hash-password'). To run without a password, set the " +
                    $"mode to '{nameof(AuthMode.Open)}'.";
            }
        }

        /// <summary>
        /// Names an auth setting the way the settings file nests it ('Auth:Mode'), the same shape the
        /// other messages here use for a nested setting. Centralised so every auth message names the
        /// section it means.
        /// </summary>
        static string AuthSetting(string setting) =>
            string.Join(':', nameof(DockerUISettings.Auth), setting);

        /// <summary>
        /// The 'AdminPasswordHash' key this build stopped reading when the credential became a
        /// deployment-supplied file. Named as a literal so an old deployment gets told, not ignored.
        /// </summary>
        const string RemovedAdminPasswordHashKey = DockerUISettings.Section + ":Auth:AdminPasswordHash";
    }
}
