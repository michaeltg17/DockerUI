namespace DockerUI.Api.Features.Auth
{
    /// <summary>
    /// The 401 every protected route answers with: an RFC 9457 problem document with the
    /// human message in 'detail' (the same shape the exception handler produces).
    /// </summary>
    internal static class UnauthorizedResponse
    {
        public const string NotSignedInDetail = "Not signed in.";
        public const string IncorrectPasswordDetail = "Incorrect password.";

        public static IResult Problem(string detail) => Results.Problem(
            title: "Unauthorized",
            detail: detail,
            statusCode: StatusCodes.Status401Unauthorized);
    }
}
