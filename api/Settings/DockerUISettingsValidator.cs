using Api.Domain;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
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

        /// <summary>
        /// How many stale entries a settings message names. Enough to fix the file by hand, bounded so
        /// a whole section of old keys cannot turn one validation error into a page of them.
        /// </summary>
        const int MaxNamedStaleEntries = 5;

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

            // 'DataPath' decides which mount the session keys and the app state are written to, so
            // it is the settings file's key or nothing - the same rule 'BaseUrl' follows. A second
            // copy in the environment resolves to whichever provider the configuration system
            // consults last, and a person reading the file cannot see which one that was; a mount
            // that satisfies it is also invisible in the file, so the two halves have to be
            // reviewed together.
            if (IsSetInFile(nameof(DockerUISettings.DataPath)) && IsSetInEnvironment(nameof(DockerUISettings.DataPath)))
            {
                validationErrors.Add(
                    $"The '{nameof(DockerUISettings.DataPath)}' setting is set in the settings file and as an environment " +
                    $"variable ('{DockerUISettings.Section}__{nameof(DockerUISettings.DataPath)}'). Keep one: it names the " +
                    "directory the session keys and the app state are written to, and two values resolve in an order nobody chose.");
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

            // The two per-card sections are lists whose entries carry their card key. A map keyed by
            // card name (what an older version wrote) cannot be read as such: the configuration
            // system turns a property name into path segments at ':', which every card key contains,
            // so the bound model sees keyless entries instead of the names the file holds. Those names
            // can only be recovered from the raw configuration, and naming them is what makes an old
            // file fixable by hand instead of silently empty.
            if (IsOldCardMap(nameof(DockerUISettings.AppSplits)))
            {
                validationErrors.Add(CardMapShapeMessage(
                    nameof(DockerUISettings.AppSplits),
                    nameof(AppSplitSettings.Key),
                    $"a '{nameof(AppSplitSettings.Services)}' list of service names",
                    OldCardNames(nameof(DockerUISettings.AppSplits))));
            }
            else if (settings.AppSplits is { } appSplits)
            {
                foreach (var split in appSplits)
                {
                    var stackKey = split.Key ?? string.Empty;

                    if (stackKey.Length == 0)
                    {
                        validationErrors.Add(
                            $"The '{DockerUISettings.Section}:{nameof(DockerUISettings.AppSplits)}' entries name the stack with a " +
                            $"'{nameof(AppSplitSettings.Key)}' value, '{AppKey.DockerProject("<project>")}'.");
                    }
                    else if (!AppKey.TryDockerTarget(stackKey, out var splitTarget) ||
                        splitTarget.Kind != AppKey.DockerTargetKind.Stack)
                    {
                        validationErrors.Add(
                            $"The '{DockerUISettings.Section}:{nameof(DockerUISettings.AppSplits)}' section names a stack by its card " +
                            $"key, not by project name: '{stackKey}' must read '{AppKey.DockerProject("<project>")}'.");
                    }

                    foreach (var service in split.Services ?? [])
                    {
                        if (string.IsNullOrWhiteSpace(service))
                            validationErrors.Add($"The '{nameof(DockerUISettings.AppSplits)}:{stackKey}' list must not contain empty service names");
                    }
                }
            }

            if (IsOldCardMap(nameof(DockerUISettings.Apps)))
            {
                validationErrors.Add(CardMapShapeMessage(
                    nameof(DockerUISettings.Apps),
                    nameof(AppUserSettings.Key),
                    "its overrides (name, url, icon, color, hidden)",
                    OldCardNames(nameof(DockerUISettings.Apps))));
            }
            else if (settings.Apps is { } appOverrides)
            {
                foreach (var appSettings in appOverrides)
                {
                    var appKey = appSettings.Key ?? string.Empty;

                    if (appKey.Length == 0)
                        validationErrors.Add(UnkeyedEntryMessage(nameof(DockerUISettings.Apps), nameof(AppUserSettings.Key)));
                    else if (!AppKey.IsQualified(appKey))
                        validationErrors.Add(UnqualifiedKeyMessage(nameof(DockerUISettings.Apps), appKey));

                    if (!IsValidIconHue(appSettings.Color))
                        validationErrors.Add($"The '{nameof(DockerUISettings.Apps)}:{appKey}:{nameof(AppUserSettings.Color)}' setting must be between 0 and {MaxIconHue}");
                }

                // Two entries for one card would make the card's settings depend on the file's
                // order, so an accidental duplicate from a hand edit is named instead.
                foreach (var duplicate in appOverrides
                    .Where(entry => !string.IsNullOrWhiteSpace(entry.Key))
                    .GroupBy(entry => entry.Key, StringComparer.Ordinal)
                    .Where(group => group.Count() > 1))
                {
                    validationErrors.Add($"The '{DockerUISettings.Section}:{nameof(DockerUISettings.Apps)}' section names the card '{duplicate.Key}' more than once; keep one entry per card");
                }
            }

            if (settings.Order is { } order)
            {
                foreach (var entry in order)
                {
                    if (!AppKey.IsQualified(entry))
                        validationErrors.Add(UnqualifiedKeyMessage(nameof(DockerUISettings.Order), entry));
                }
            }

            if (settings.KnownApps is { } knownApps)
            {
                foreach (var appKey in knownApps)
                {
                    if (!AppKey.IsQualified(appKey))
                        validationErrors.Add(UnqualifiedKeyMessage(nameof(DockerUISettings.KnownApps), appKey));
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
        /// The message for a settings entry that names a card by bare name instead of by card
        /// key. This build keys cards by source (see <see cref="AppKey"/>), and an
        /// unqualified key is always a file written by an older version: naming the grammar is
        /// what makes the failure fixable rather than mysterious.
        /// </summary>
        static string UnqualifiedKeyMessage(string section, string entry) =>
            $"The '{DockerUISettings.Section}:{section}' entry '{entry}' is an app name, not a card key. Cards are keyed by " +
            $"their source and what makes them unique within it: {AppKey.Grammar}. Re-create " +
            "the section with the current keys (the dashboard writes them itself), or delete it and let the dashboard " +
            "rewrite it.";

        /// <summary>
        /// Whether a per-card section is the map form an older version wrote: a current list always
        /// arrives as indexed children ('0', '1', …), so any other child name is a card name that the
        /// configuration system took for a path segment.
        /// </summary>
        bool IsOldCardMap(string sectionName) => OldCardNames(sectionName).Any();

        /// <summary>
        /// The card names a map-form per-card section holds, as far as they survive: a card key was
        /// cut at its first ':', so the section's direct children are what the file spells there.
        /// </summary>
        IEnumerable<string> OldCardNames(string sectionName) =>
            configuration.GetSection($"{DockerUISettings.Section}:{sectionName}").GetChildren()
                .Where(child => !IsListIndex(child.Key))
                .Select(child => child.Key);

        static bool IsListIndex(string key) => key.Length > 0 && key.All(char.IsAsciiDigit);

        /// <summary>
        /// Whether a settings-file provider (the JSON file, and only that) supplies this setting.
        /// The bound value cannot tell: it is what the providers merge into. Chained providers are
        /// deliberately not followed - the host's configuration is chained in and holds the same
        /// sources again, which would report every setting as set twice.
        /// </summary>
        bool IsSetInFile(string setting) =>
            configuration is IConfigurationRoot root &&
            root.Providers.OfType<FileConfigurationProvider>().Any(provider => provider.TryGet(Setting(setting), out _));

        /// <summary>Whether the environment supplies this setting (the 'DockerUI__…' form).</summary>
        bool IsSetInEnvironment(string setting) =>
            configuration is IConfigurationRoot root &&
            root.Providers.OfType<EnvironmentVariablesConfigurationProvider>().Any(provider => provider.TryGet(Setting(setting), out _));

        static string Setting(string setting) => string.Join(':', DockerUISettings.Section, setting);

        /// <summary>
        /// The message for a per-card section written as a map keyed by card name. Naming the names
        /// is the point: the bound model cannot show them (they became path segments), and an operator
        /// fixing the file by hand needs to know which entries to rewrite.
        /// </summary>
        static string CardMapShapeMessage(string sectionName, string keyMember, string otherMembers, IEnumerable<string> names)
        {
            var listed = string.Join(", ", names.Take(MaxNamedStaleEntries).Select(name => $"'{name}'"));

            return $"The '{DockerUISettings.Section}:{sectionName}' section is written as a map keyed by card name ({listed}). " +
                $"This build writes it as a list in which every entry carries its card key in a '{keyMember}' member plus " +
                $"{otherMembers}: a card key cannot be a JSON property name in this file, because ':' is also the configuration " +
                $"path separator, so such a name never arrives whole. Cards are keyed by their source and what makes them " +
                $"unique within it: {AppKey.Grammar}. Re-create the section with '{keyMember}' values (the dashboard writes " +
                "it itself), or delete it and let the dashboard rewrite it.";
        }

        /// <summary>
        /// The message for a per-card entry that carries no key at all. That is what an older
        /// version's map-form section looks like once the configuration system has read it: the
        /// card names became path segments, so nothing in the entry identifies a card any more.
        /// Saying so is what keeps a stale file from reading as an empty settings section - which
        /// would silently drop hidden cards, pinned order and colors.
        /// </summary>
        static string UnkeyedEntryMessage(string section, string keyMember) =>
            $"The '{DockerUISettings.Section}:{section}' section has an entry with no '{keyMember}' value. This build writes " +
            $"that section as a list of entries that each name their card ('{{\"{keyMember}\": \"Docker:<project>\", ...}}'); an " +
            "older version wrote it as a map keyed by card name, which cannot be read here because ':' is also the " +
            $"configuration path separator. Cards are keyed by their source and what makes them unique within it: " +
            $"{AppKey.Grammar}. Re-create the section in the current form (the dashboard writes it itself), or delete it " +
            "and let the dashboard rewrite it.";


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
