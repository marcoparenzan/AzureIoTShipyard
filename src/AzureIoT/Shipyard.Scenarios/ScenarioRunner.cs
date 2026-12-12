using DotNetAzureHarness.RestCore.Auth;
using DotNetAzureHarness.RestCore.Http;

namespace Shipyard.Scenarios;

/// <summary>Runs scenarios of a project folder, the same way for every front end.</summary>
public static class ScenarioRunner
{
    /// <summary>Scenarios that delete resources or make credentials stop working.</summary>
    public static bool IsDestructive(string id) => id.ToUpperInvariant() is "S7" or "S98" or "S99" or "S100";

    /// <summary>
    /// Loads the settings of the folder and runs the scenarios in order, stopping after the first failed verification.
    /// Returns the number of failed verifications.
    /// </summary>
    /// <param name="folder">Project folder.</param>
    /// <param name="ids">Scenario ids.</param>
    /// <param name="log">Receives the output lines.</param>
    /// <param name="observer">Optional trace of every request.</param>
    /// <param name="ct">Cancellation.</param>
    public static async Task<int> RunAsync(string folder, IReadOnlyList<string> ids, Action<string> log, IRestObserver? observer = null, CancellationToken ct = default)
    {
        var settings = ScenarioSettings.Load(folder);
        var previous = Environment.GetEnvironmentVariable("AZURE_CONFIG_DIR");
        if (settings.AzureConfigDir is { Length: > 0 } azureConfig)
            Environment.SetEnvironmentVariable("AZURE_CONFIG_DIR", azureConfig);
        try
        {
            using var rest = new RestClient(options: new RestClientOptions { Observer = observer });
            return await RunAsync(folder, ids, log, rest, new AzureCliTokenProvider().WithCache(), ct).ConfigureAwait(false);
        }
        finally
        {
            Environment.SetEnvironmentVariable("AZURE_CONFIG_DIR", previous);
        }
    }

    /// <summary>
    /// The same, with the HTTP pipeline and the sign-in of the caller (an application that already signed in);
    /// <see cref="ScenarioSettings.AzureConfigDir"/> is not used.
    /// </summary>
    public static async Task<int> RunAsync(string folder, IReadOnlyList<string> ids, Action<string> log, RestClient rest, ITokenProvider tokens, CancellationToken ct = default)
    {
        var scenarios = ids.Select(ScenarioCatalog.Find).ToList();
        var settings = ScenarioSettings.Load(folder);
        if (settings.Problems() is { Count: > 0 } problems)
            throw new InvalidOperationException("Incomplete settings: " + string.Join("; ", problems));

        var context = new ScenarioContext(settings, folder, rest, tokens, log);
        foreach (var scenario in scenarios)
        {
            log($"== {scenario.Id} {scenario.Title}");
            try
            {
                await scenario.RunAsync(context, ct).ConfigureAwait(false);
            }
            catch (AzureRestException e) when (e.Claims is not null)
            {
                log(e.Message);
                log($"Sign in again: az login --scope https://management.core.windows.net//.default --claims-challenge {e.Claims}");
                return context.Failures + 1;
            }

            // A failed verification makes the later scenarios meaningless.
            if (context.Failures > 0)
                break;
        }

        log(context.Failures == 0 ? "Done: all verifications passed." : $"Done: {context.Failures} verification(s) FAILED.");
        return context.Failures;
    }
}
