using E2E.Api;

namespace E2E.Environments;

/// <summary>The <see cref="ScenarioEnvironment"/> for the basic scenario (default settings).</summary>
public sealed class BasicEnvironment : ScenarioEnvironment
{
    /// <summary>
    /// The settings document this dashboard answered with before any test ran - the configuration its
    /// baseline settings file produces. <see cref="E2E.Tests.Basic.ScenarioStateGuard"/> restores the file
    /// until the answer matches this again. Read from the running app rather than derived from the file,
    /// because what a test sees is the answer, and the document is bound from the whole configuration, so
    /// name, shortcuts, order and per-card entries are all part of one comparison.
    /// </summary>
    public string BaselineSettingsAnswer { get; private set; } = string.Empty;

    public BasicEnvironment() : base(Scenarios.Basic)
    {
    }

    protected override async Task RecordAnsweredBaselineAsync(CancellationToken cancellationToken)
    {
        using var client = new ScenarioApiClient(this);
        BaselineSettingsAnswer = (await client.GetSettingsAsync(cancellationToken).ConfigureAwait(false))
            .GetRawText();
    }
}

/// <summary>The <see cref="ScenarioEnvironment"/> for the settings scenario (per-app settings).</summary>
public sealed class SettingsEnvironment : ScenarioEnvironment
{
    public SettingsEnvironment() : base(Scenarios.Settings)
    {
    }
}

/// <summary>The <see cref="ScenarioEnvironment"/> for the error scenario (unreachable daemon).</summary>
public sealed class ErrorEnvironment : ScenarioEnvironment
{
    public ErrorEnvironment() : base(Scenarios.Error)
    {
    }
}

/// <summary>The <see cref="ScenarioEnvironment"/> for the LAN discovery scenario (on-demand scan).</summary>
public sealed class LanEnvironment : ScenarioEnvironment
{
    public LanEnvironment() : base(Scenarios.Lan)
    {
    }
}

/// <summary>The <see cref="ScenarioEnvironment"/> for the read-only settings scenario (boot failure).</summary>
public sealed class ReadOnlySettingsEnvironment : ScenarioEnvironment
{
    public ReadOnlySettingsEnvironment() : base(Scenarios.ReadOnlySettings)
    {
    }
}

/// <summary>The <see cref="ScenarioEnvironment"/> for settings that name cards by bare app name (boot failure).</summary>
public sealed class LegacyCardNamesEnvironment : ScenarioEnvironment
{
    public LegacyCardNamesEnvironment() : base(Scenarios.LegacyCardNames)
    {
    }
}

/// <summary>The <see cref="ScenarioEnvironment"/> for a settings file whose card entries are wrong (boot failure).</summary>
public sealed class BrokenCardSettingsEnvironment : ScenarioEnvironment
{
    public BrokenCardSettingsEnvironment() : base(Scenarios.BrokenCardSettings)
    {
    }
}

/// <summary>The <see cref="ScenarioEnvironment"/> for a deployment that names its own state directory.</summary>
public sealed class StatePathEnvironment : ScenarioEnvironment
{
    public StatePathEnvironment() : base(Scenarios.StatePath)
    {
    }
}

/// <summary>The <see cref="ScenarioEnvironment"/> for an unwritable state directory (boot failure).</summary>
public sealed class StatePathUnwritableEnvironment : ScenarioEnvironment
{
    public StatePathUnwritableEnvironment() : base(Scenarios.StatePathUnwritable)
    {
    }
}

/// <summary>The <see cref="ScenarioEnvironment"/> for a state directory set in the file and the environment (boot failure).</summary>
public sealed class StatePathConflictEnvironment : ScenarioEnvironment
{
    public StatePathConflictEnvironment() : base(Scenarios.StatePathConflict)
    {
    }
}

/// <summary>The <see cref="ScenarioEnvironment"/> for a key ring directory that cannot hold a key (boot failure).</summary>
public sealed class StatePathRingUnwritableEnvironment : ScenarioEnvironment
{
    public StatePathRingUnwritableEnvironment() : base(Scenarios.StatePathRingUnwritable)
    {
    }
}

/// <summary>The <see cref="ScenarioEnvironment"/> for the kubernetes scenario (kind cluster backend).</summary>
public sealed class KubernetesEnvironment : ScenarioEnvironment
{
    public KubernetesEnvironment() : base(Scenarios.Kubernetes)
    {
    }
}

/// <summary>The <see cref="ScenarioEnvironment"/> for the hash-file scenario (the only credential this build reads).</summary>
public sealed class AuthHashFileEnvironment : ScenarioEnvironment
{
    public AuthHashFileEnvironment() : base(Scenarios.AuthHashFile)
    {
    }
}

/// <summary>The <see cref="ScenarioEnvironment"/> for the open-mode-with-credential contradiction (boot failure).</summary>
public sealed class AuthOpenWithCredentialEnvironment : ScenarioEnvironment
{
    public AuthOpenWithCredentialEnvironment() : base(Scenarios.AuthOpenWithCredential)
    {
    }
}

/// <summary>The <see cref="ScenarioEnvironment"/> for password mode without a credential (boot failure).</summary>
public sealed class AuthWithoutCredentialEnvironment : ScenarioEnvironment
{
    public AuthWithoutCredentialEnvironment() : base(Scenarios.AuthWithoutCredential)
    {
    }
}

/// <summary>The <see cref="ScenarioEnvironment"/> for a hash below the accepted work factor (boot failure).</summary>
public sealed class AuthWeakHashEnvironment : ScenarioEnvironment
{
    public AuthWeakHashEnvironment() : base(Scenarios.AuthWeakHash)
    {
    }
}

/// <summary>The <see cref="ScenarioEnvironment"/> for the sign-in attempt limit (a bounded brute force).</summary>
public sealed class AuthRateLimitedEnvironment : ScenarioEnvironment
{
    public AuthRateLimitedEnvironment() : base(Scenarios.AuthRateLimited)
    {
    }
}
