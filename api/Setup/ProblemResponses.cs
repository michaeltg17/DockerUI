namespace DockerUI.Api.Setup;

/// <summary>
/// The answers a verb can give that no response type describes: the RFC 9457 documents this app's exception
/// handler writes (<see cref="ExceptionHandlerConfigurator"/>). They are named here because the handler is
/// what produces them - an endpoint returns its own success and throws for everything else - and because a
/// document that describes only the success of a route describes half of it.
/// </summary>
internal static class ProblemResponses
{
    /// <summary>
    /// The refusals a route addressed by a card key can meet: a value that is not a card key at all, a key
    /// no card has, the thing itself refusing the action, and the daemon or cluster being unreachable. Every
    /// verb that takes <c>?app=&lt;key&gt;</c> can answer each of them, and the document says so in the same
    /// words for all of them.
    /// </summary>
    public static RouteHandlerBuilder WithCardVerbProblems(this RouteHandlerBuilder verb) => verb
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

    /// <summary>The one refusal a read of this app's own state can meet: the daemon behind it is unreachable.</summary>
    public static RouteHandlerBuilder WithDaemonProblem(this RouteHandlerBuilder verb) =>
        verb.ProducesProblem(StatusCodes.Status503ServiceUnavailable);

    /// <summary>
    /// The refusals of the two verbs that act on the dashboard's own card: the runtime being unreachable, and
    /// the one answer only those verbs have - this process is not running in a container, so it has no card of
    /// its own to act on. That answer is this app's own failure to answer, so it is a 500 like any other.
    /// </summary>
    public static RouteHandlerBuilder WithSelfVerbProblems(this RouteHandlerBuilder verb) => verb
        .ProducesProblem(StatusCodes.Status500InternalServerError)
        .WithDaemonProblem();
}
