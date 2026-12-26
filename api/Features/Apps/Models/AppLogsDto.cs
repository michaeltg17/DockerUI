namespace DockerUI.Api.Features.Apps.Models
{
    /// <summary>
    /// The recent logs of an app's containers, headed by a per-container name.
    /// <paramref name="Truncated"/> says the byte bound removed older output of at least one unit
    /// (the newest output of every unit is always there), which is what the dialog's notice says.
    /// </summary>
    internal sealed record AppLogsDto(string Logs, bool Truncated);
}
