using System.Collections.Concurrent;
using System.Text.Json;
using E2E.Environments;

namespace E2E.Playwright;

/// <summary>
/// Writes the JavaScript coverage reports one browser session collected (the driver's
/// Page-channel 'stopJSCoverage' answers, { entries: [ ScriptCoverage, ... ] }) to a dump
/// under that scenario's 'e2e' coverage directory: one file per session, numbered per
/// scenario in the order its sessions ran ('context-1.v8.json', 'context-2.v8.json'),
/// each holding a single { result: [ ScriptCoverage, ... ] } payload. The suite's convert
/// step (e2e/coverage/convert.mjs) merges every '*.v8.json' dump of a scenario and remaps
/// it to ui/src through the e2e image's source maps.
/// A session that captured nothing writes no dump and records why in 'coverage-error.txt'
/// beside the dumps it did not write: the collection step (ci.sh) counts these dumps to
/// decide whether the UI was measured at all, so an empty file would be counted as coverage
/// that does not exist - and the reason the capture failed would stay in one test's output,
/// which a green run never prints.
/// </summary>
internal static class JsCoverageDump
{
    const string ErrorFileName = "coverage-error.txt";

    static readonly ConcurrentDictionary<string, int> ScenarioCounters = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, bool> ReportedScenarios = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Writes one session's dump and reports whether it held any script coverage. A dump
    /// with nothing in it is not written: its absence, plus <see cref="ReportUnavailable"/>,
    /// is what the collector reads.
    /// </summary>
    public static bool Write(string scenarioName, IReadOnlyList<JsonElement> stopResponses)
    {
        List<JsonElement> scripts = [];

        foreach (var stopResponse in stopResponses)
        {
            // Each stopJSCoverage answer carries its page's ScriptCoverage entries.
            if (stopResponse.ValueKind == JsonValueKind.Object &&
                stopResponse.TryGetProperty("entries", out var pageCoverage) &&
                pageCoverage.ValueKind == JsonValueKind.Array)
            {
                scripts.AddRange(pageCoverage.EnumerateArray());
            }
        }

        if (scripts.Count == 0)
            return false;

        var number = ScenarioCounters.AddOrUpdate(scenarioName, 1, static (_, current) => current + 1);

        using var file = File.Create(Path.Combine(ScenarioDirectory(scenarioName), $"context-{number}.v8.json"));
        using var writer = new Utf8JsonWriter(file);

        writer.WriteStartObject();
        writer.WritePropertyName("result");
        writer.WriteStartArray();

        foreach (var scriptCoverage in scripts)
            scriptCoverage.WriteTo(writer);

        writer.WriteEndArray();
        writer.WriteEndObject();

        return true;
    }

    /// <summary>
    /// Records why this scenario has no browser coverage, for the step that collects the
    /// reports after the run. The first reason wins: one unusable client is followed by
    /// every session of that scenario, and only the first answer says what failed.
    /// </summary>
    public static void ReportUnavailable(string scenarioName, string reason)
    {
        if (!ReportedScenarios.TryAdd(scenarioName, true))
            return;

        File.WriteAllText(Path.Combine(ScenarioDirectory(scenarioName), ErrorFileName), reason);
    }

    static string ScenarioDirectory(string scenarioName)
    {
        var directory = Paths.CombineE2e("coverage", scenarioName);
        Directory.CreateDirectory(directory);
        return directory;
    }
}
