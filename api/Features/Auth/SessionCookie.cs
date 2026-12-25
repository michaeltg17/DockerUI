namespace DockerUI.Api.Features.Auth;

/// <summary>
/// The cookie that carries a session, set by <c>POST /api/auth/login</c> and checked by every request the
/// dashboard's own client makes. It is named here rather than in the authentication wiring because the
/// OpenAPI document describes it to clients that are not the dashboard: a script that signs in needs to know
/// which cookie it is being handed, and a cookie described under another name is a wrong document.
/// </summary>
internal static class SessionCookie
{
    public const string Name = "dockerui.auth";
}
