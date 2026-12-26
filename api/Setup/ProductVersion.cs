using System.Reflection;

namespace DockerUI.Api.Setup
{
    /// <summary>
    /// The version of the running build, as one string. Its source is <c>&lt;Version&gt;</c> in
    /// api/DockerUI.Api.csproj, the only place a version is written: merging a PR that bumps it publishes a
    /// release, and the beta workflow passes <c>&lt;version&gt;-beta.N</c> to the image build as a
    /// command-line input (AGENTS.md §Releases and beta builds). The running process reads the
    /// assembly attribute back so a deployment can say which build it is serving - that is what
    /// makes a beta pin testable. Nothing here parses, validates or reassembles the value.
    /// </summary>
    internal static class ProductVersion
    {
        /// <summary>
        /// What is reported when the assembly carries no informational version. Only reachable when
        /// a build turns off assembly-info generation, which no shipped image does.
        /// </summary>
        const string Unknown = "unknown";

        /// <summary>
        /// The informational version of this assembly: <c>0.1.0</c> for a release build,
        /// <c>0.1.0-beta.3</c> for that beta. Read once and kept - the value cannot change while
        /// the process runs, and every caller (the settings response, the dashboard menu) must see
        /// the same string.
        /// </summary>
        public static string Value { get; } = Read();

        static string Read()
        {
            var informational = typeof(ProductVersion)
                .Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion;

            return string.IsNullOrWhiteSpace(informational) ? Unknown : informational.Trim();
        }
    }
}
