using System.Reflection;
using System.Text.Json;
using Microsoft.Playwright;

namespace E2E.Playwright;

/// <summary>
/// Drives the Playwright driver's Page-coverage channel commands ('startJSCoverage' /
/// 'stopJSCoverage'). The bundled driver implements them and its generated client channel
/// has them (they back the JS client's coverage API), but the .NET public API has no
/// coverage surface and the raw CDP Coverage domain is closed to client sessions, so the
/// commands go through the page object's internal channel, reached by reflection.
///
/// That seam is internal and it moves, so it was read off the package rather than assumed -
/// measured against the two versions in the NuGet cache:
/// <list type="bullet">
///   <item>1.65 (<c>Microsoft.Playwright.Transport</c>): no protocol <c>Channel</c> class at
///   all, and a generic
///   <c>Connection.SendMessageToServerAsync&lt;JsonElement&gt;(channel, method, dictionary, keepNulls, timeout)</c>
///   that answered with the JSON of the reply;</item>
///   <item>1.66 (<c>Microsoft.Playwright.Impl</c>): a generated <c>Protocol.Channel</c> per
///   channel type, no generic connection method, a connection method that asserts the call
///   runs on the connection's dispatcher thread, and a reply that is validated into a typed
///   protocol object before the caller sees it.</item>
/// </list>
/// What is called here is the seam the 1.66 client builds its own API on:
/// <c>Channel.CallAsync(method, params, TimeoutOptions)</c>, which every generated channel
/// method funnels into and which therefore owns the parameter validation, the call
/// bookkeeping and the hop onto the dispatcher thread. Calling the bare connection method
/// would be a second, unvalidated way in - and 1.66 would refuse it off the thread.
///
/// Because a 1.66 reply arrives typed rather than as JSON, it is written back out with
/// camelCase names: those are the names the driver itself puts on the wire (the reply's
/// validator maps <c>startOffset</c>/<c>endOffset</c>/<c>count</c> onto those properties),
/// and they are the names the suite's converter feeds to v8-to-istanbul.
///
/// Everything here stays best effort: if a client update moves the seam again, the callers
/// treat coverage as unavailable and the tests still run - and the collection step (ci.sh)
/// then fails the run over the missing report, so "unavailable" can never again be mistaken
/// for "measured" (#313).
/// </summary>
internal static class PageCoverageChannel
{
    const string ChannelField = "_channel";
    const string CallMethod = "CallAsync";

    const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    static readonly JsonSerializerOptions WireNames = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static async Task<JsonElement> SendAsync(IPage page, string method, Dictionary<string, object>? args = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentException.ThrowIfNullOrWhiteSpace(method);

        // The channel field lives on the internal ChannelOwner base of the page object, so
        // walk the type hierarchy (the page type itself does not declare it).
        object? channel = null;

        for (Type? type = page.GetType(); type is not null && channel is null; type = type.BaseType)
            channel = type.GetField(ChannelField, InstanceMembers | BindingFlags.DeclaredOnly)?.GetValue(page);

        if (channel is null)
            throw new NotSupportedException($"The Playwright page object carries no '{ChannelField}'.");

        var call = channel.GetType().GetMethods(InstanceMembers).FirstOrDefault(IsChannelCall)
            ?? throw new NotSupportedException($"The Playwright page channel exposes no '{CallMethod}(string, object, …)'.");

        // The client's own timeout options: a default one carries no timeout, which is what
        // the client itself passes for a command the driver answers without waiting.
        var timeoutOptions = Activator.CreateInstance(call.GetParameters()[2].ParameterType);
        var reply = await InvokeAsync(call, channel, [method, args ?? [], timeoutOptions]).ConfigureAwait(false);

        return AsJson(reply);
    }

    /// <summary>
    /// The channel's own call: the method name, its parameters as a plain object, and the
    /// client's timeout options. The generic overload is deliberately not used - it asks for
    /// the result type, and a validated reply is the protocol type, not that one.
    /// </summary>
    static bool IsChannelCall(MethodInfo info)
    {
        var parameters = info.GetParameters();

        return !info.IsGenericMethodDefinition
            && parameters.Length == 3
            && parameters[0].ParameterType == typeof(string)
            && parameters[1].ParameterType == typeof(object)
            && !parameters[2].ParameterType.IsValueType;
    }

    static async Task<object?> InvokeAsync(MethodInfo call, object channel, object?[] arguments)
    {
        var task = call.Invoke(channel, arguments) as Task<object>
            ?? throw new NotSupportedException($"'{CallMethod}' answered with something other than a task of the reply.");

        return await task.ConfigureAwait(false);
    }

    /// <summary>
    /// The reply as JSON. A command with no answer ('startJSCoverage') stays the default
    /// element, which no caller reads; a command with one answers with a protocol object,
    /// and writing it with the wire names is what makes the converter's input what it was
    /// before the client typed its replies.
    /// </summary>
    static JsonElement AsJson(object? reply) => reply switch
    {
        null => default,
        JsonElement element => element,
        _ => JsonSerializer.SerializeToElement(reply, WireNames),
    };
}
