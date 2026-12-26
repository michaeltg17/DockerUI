using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DockerUI.Api.Features.Auth
{
    /// <summary>
    /// A password hash in the PHC string format (https://c2sp.org/phc-strings):
    /// <c>$&lt;id&gt;[$v=&lt;version&gt;][$&lt;param&gt;=&lt;value&gt;(,&lt;param&gt;)*][$&lt;b64-salt&gt;[$&lt;b64-hash&gt;]]</c>.
    /// That is the format the standard tools emit - <c>argon2</c>, <c>mkpasswd -m argon2</c>,
    /// libsodium, PHP's <c>password_hash</c> - so a verifier the deployment supplies is a file any of
    /// them produced, not a private format only this app can read.
    /// This type owns the grammar and the canonical-encoding rules only (identifier, version,
    /// parameter syntax, unpadded base64); which algorithm and work factor the dashboard accepts is
    /// <see cref="PasswordHash"/>'s policy.
    /// </summary>
    internal sealed partial class PhcString
    {
        /// <summary>The separator between a PHC string's sections.</summary>
        public const char SectionSeparator = '$';

        /// <summary>The identifier character set the grammar allows ([a-z0-9-], at most this many characters).</summary>
        public const int MaximumIdLength = 63;

        /// <summary>The longest parameter name the grammar allows.</summary>
        public const int MaximumParameterNameLength = 32;

        /// <summary>The longest parameter value the grammar allows.</summary>
        public const int MaximumParameterValueLength = 64;

        /// <summary>The Argon2 version the PHC and Argon2 specs define; a missing 'v=' section means this.</summary>
        public const int DefaultVersion = 19;

        /// <summary>The lowest version this parser accepts.</summary>
        public const int MinimumVersion = 16;

        /// <summary>The highest version this parser accepts (a newer one is refused, not guessed).</summary>
        public const int MaximumVersion = 19;

        /// <summary>The longest encoded blob accepted, so a file of junk fails here rather than in the KDF.</summary>
        public const int MaximumEncodedLength = 1_000;

        const string VersionPrefix = "v=";
        const char ParameterSeparator = ',';
        const char ParameterAssignment = '=';

        /// <summary>A valid PHC identifier: lower-case letters, digits and hyphens.</summary>
        [GeneratedRegex("^[a-z0-9-]{1,63}$", RegexOptions.CultureInvariant)]
        private static partial Regex IdRegex();

        /// <summary>A valid PHC parameter name.</summary>
        [GeneratedRegex("^[a-zA-Z0-9]{1,32}$", RegexOptions.CultureInvariant)]
        private static partial Regex ParameterNameRegex();

        /// <summary>A PHC base64 section: the standard alphabet with the padding omitted.</summary>
        [GeneratedRegex("^[A-Za-z0-9+/]*={0,2}$", RegexOptions.CultureInvariant)]
        private static partial Regex Base64Regex();

        /// <summary>
        /// Parses one PHC string, refusing anything the format does not define: an uppercase or
        /// otherwise invalid identifier, a version outside the supported range, malformed or repeated
        /// parameters, padded base64, or a section after the hash.
        /// </summary>
        /// <param name="value">The string to parse, without surrounding whitespace.</param>
        /// <param name="parsed">The parsed sections when the method returns true.</param>
        /// <param name="failureReason">Why the value is not an acceptable PHC string, for the boot message.</param>
        public static bool TryParse(
            [NotNullWhen(true)] string? value,
            [NotNullWhen(true)] out ParsedPhcString? parsed,
            [NotNullWhen(false)] out string? failureReason)
        {
            parsed = null;
            failureReason = null;

            if (string.IsNullOrWhiteSpace(value))
            {
                failureReason = "it is empty";
                return false;
            }

            if (value.Length > MaximumEncodedLength)
            {
                failureReason = $"it is longer than {MaximumEncodedLength} characters";
                return false;
            }

            if (value[0] != SectionSeparator)
            {
                failureReason = "it does not start with the '$' section separator the format requires";
                return false;
            }

            var sections = value[1..].Split(SectionSeparator);

            if (sections.Any(section => section.Length == 0))
            {
                // The grammar has no empty section: every '$' separates two sections, so an empty one
                // is a doubled or trailing separator - a copied blob with a stray character.
                failureReason = "it has an empty section (a '$' doubled or left at the end)";
                return false;
            }

            if (!IdRegex().IsMatch(sections[0]))
            {
                // The usual cause, and the one worth spelling out: the format this app used before
                // PHC strings looks similar and is not one.
                failureReason = $"its algorithm identifier '{sections[0]}' is not a PHC identifier " +
                    $"(lower-case letters, digits and hyphens, at most {MaximumIdLength} characters)";
                return false;
            }

            var index = 1;
            var version = DefaultVersion;

            if (index < sections.Length && sections[index].StartsWith(VersionPrefix, StringComparison.Ordinal))
            {
                if (!int.TryParse(sections[index][VersionPrefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out version) ||
                    version < MinimumVersion ||
                    version > MaximumVersion)
                {
                    failureReason = $"its version must be between {MinimumVersion} and {MaximumVersion}";
                    return false;
                }

                index++;
            }

            IReadOnlyList<PhcParameter> parameters = [];

            if (index < sections.Length && sections[index].Contains(ParameterSeparator, StringComparison.Ordinal))
            {
                if (!TryParseParameters(sections[index], out parameters, out failureReason))
                    return false;

                index++;
            }

            byte[]? salt = null;
            byte[]? hash = null;

            if (index < sections.Length)
            {
                if (!TryDecodeBase64(sections[index], out salt, out failureReason))
                    return false;

                index++;
            }

            if (index < sections.Length)
            {
                if (!TryDecodeBase64(sections[index], out hash, out failureReason))
                    return false;

                index++;
            }

            if (index < sections.Length)
            {
                failureReason = $"it has {sections.Length - index} section(s) after the hash";
                return false;
            }

            parsed = new ParsedPhcString(sections[0], version, parameters, salt, hash);
            return true;
        }

        /// <summary>
        /// Writes the sections back out as a PHC string (unpadded base64). The version section is
        /// always written: the grammar makes it optional and a missing one means 19, but every Argon2
        /// tool writes it, and a blob an operator compares against another tool's output should look
        /// like that tool's output.
        /// </summary>
        public static string Format(
            string id,
            int version,
            IReadOnlyList<PhcParameter> parameters,
            byte[] salt,
            byte[] hash)
        {
            var builder = new StringBuilder();
            builder.Append(SectionSeparator).Append(id);
            builder.Append(SectionSeparator).Append(VersionPrefix).Append(version.ToString(CultureInfo.InvariantCulture));

            if (parameters.Count > 0)
            {
                builder.Append(SectionSeparator);

                foreach (var (index, parameter) in parameters.Select((parameter, index) => (index, parameter)))
                {
                    // A comma before every parameter but the first: the section is a comma-separated
                    // list, and the separator belongs between the entries, not in front of them.
                    if (index > 0)
                        builder.Append(ParameterSeparator);

                    builder
                        .Append(parameter.Name)
                        .Append(ParameterAssignment)
                        .Append(parameter.Value.ToString(CultureInfo.InvariantCulture));
                }
            }

            return builder
                .Append(SectionSeparator).Append(EncodeBase64(salt))
                .Append(SectionSeparator).Append(EncodeBase64(hash))
                .ToString();
        }

        static bool TryParseParameters(string section, out IReadOnlyList<PhcParameter> parameters, [NotNullWhen(false)] out string? failureReason)
        {
            var parsed = new List<PhcParameter>();
            failureReason = null;

            foreach (var entry in section.Split(ParameterSeparator))
            {
                var assignment = entry.IndexOf(ParameterAssignment, StringComparison.Ordinal);
                var name = assignment < 0 ? string.Empty : entry[..assignment];

                if (assignment < 1 ||
                    !ParameterNameRegex().IsMatch(name) ||
                    entry.Length - assignment - 1 > MaximumParameterValueLength ||
                    !int.TryParse(entry[(assignment + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                {
                    parameters = [];
                    failureReason = $"its parameter section '{entry}' is not 'name=value' with a decimal value";
                    return false;
                }

                if (parsed.Exists(existing => existing.Name == name))
                {
                    parameters = [];
                    failureReason = $"its parameter '{name}' is repeated";
                    return false;
                }

                parsed.Add(new PhcParameter(name, value));
            }

            parameters = parsed;
            return true;
        }

        static bool TryDecodeBase64(string section, out byte[]? bytes, [NotNullWhen(false)] out string? failureReason)
        {
            failureReason = null;

            // The format defines base64 *without* padding and the decoder silently accepts both, so a
            // padded section is refused here: no PHC writer emits one.
            if (section.Contains('=', StringComparison.Ordinal) || section.Length % 4 == 1 || !Base64Regex().IsMatch(section))
            {
                bytes = null;
                failureReason = $"its base64 section '{section}' is not unpadded base64";
                return false;
            }

            try
            {
                // The padding the format omits is added back here: .NET's decoder only takes a
                // multiple of four characters, and '(4 - len % 4) % 4' equals signs are exactly what
                // the encoder trimmed.
                var padded = section.Length == 0 ? string.Empty : section + new string('=', (4 - (section.Length % 4)) % 4);

                bytes = padded.Length == 0 ? [] : Convert.FromBase64String(padded);
                return true;
            }
            catch (FormatException)
            {
                bytes = null;
                failureReason = $"its base64 section '{section}' is not valid base64";
                return false;
            }
        }

        static string EncodeBase64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=');
    }

    /// <summary>One PHC parameter ('m', 't', 'p', …) exactly as written in the string.</summary>
    internal readonly record struct PhcParameter(string Name, int Value);

    /// <summary>The sections of a parsed PHC string, before any algorithm-specific checks.</summary>
    internal sealed record ParsedPhcString(
        string Id,
        int Version,
        IReadOnlyList<PhcParameter> Parameters,
        byte[]? Salt,
        byte[]? Hash);
}
