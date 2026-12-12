using DotNetAzureHarness.RestCore.Auth;
using DotNetAzureHarness.RestCore.Http;
using Shipyard.Scenarios;

namespace AzureIoTShipyard;

/// <summary><c>scenario list | show | init | run</c>: the REST scenarios from the command line.</summary>
public static class ScenarioCommand
{
    private const string Usage = """
        scenario list
        scenario show <id>
        scenario init --project <name> [--set key=value ...]
        scenario run <id> [<id> ...] --project <name> [--trace]

        Common option: --config-path <folder> (default: AZURE_IOT_SHIPYARD_CONFIG_PATH).
        """;

    public static async Task<int> RunAsync(string[] args, TextWriter output, CancellationToken ct)
    {
        string? project = null, configPath = null;
        var trace = false;
        var names = new List<string>();
        var values = new List<KeyValuePair<string, string>>();
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => ++i < args.Length ? args[i] : throw new ArgumentException($"Missing value for {args[i - 1]}");
            switch (args[i])
            {
                case "--project": project = Next(); break;
                case "--config-path": configPath = Next(); break;
                case "--trace": trace = true; break;
                case "--set":
                    var pair = Next();
                    var at = pair.IndexOf('=');
                    if (at < 1) throw new ArgumentException("--set needs key=value");
                    values.Add(new(pair[..at], pair[(at + 1)..]));
                    break;
                default:
                    if (args[i].StartsWith('-')) throw new ArgumentException($"Unknown option: {args[i]}");
                    names.Add(args[i]);
                    break;
            }
        }

        var verb = names.Count > 0 ? names[0] : "";
        var ids = names.Skip(1).ToList();
        switch (verb)
        {
            case "list":
                foreach (var s in ScenarioCatalog.All) output.WriteLine($"{s.Id,-4} {s.Title}");
                return 0;
            case "show" when ids.Count == 1:
                var shown = ScenarioCatalog.Find(ids[0]);
                output.WriteLine($"{shown.Id} {shown.Title}");
                foreach (var step in shown.Steps) output.WriteLine($"  - {step}");
                return 0;
            case "init" or "run" when project is not null:
                break;
            default:
                output.WriteLine(Usage);
                return 2;
        }

        var folder = ScenarioSettings.Folder(ConfigurationStore.ResolvePath(configPath), project!);
        if (verb == "init")
        {
            var existing = File.Exists(Path.Combine(folder, "settings.json")) ? ScenarioSettings.Load(folder) : new ScenarioSettings();
            var updated = existing.With(values);
            updated.Save(folder);
            output.WriteLine($"Saved {Path.Combine(folder, "settings.json")}");
            foreach (var problem in updated.Problems()) output.WriteLine($"  still to set: {problem}");
            return updated.Problems().Count == 0 ? 0 : 2;
        }

        if (ids.Count == 0)
        {
            output.WriteLine(Usage);
            return 2;
        }

        var scenarios = ids.Select(ScenarioCatalog.Find).ToList();
        var settings = ScenarioSettings.Load(folder);
        if (settings.Problems() is { Count: > 0 } problems)
            throw new InvalidOperationException("Incomplete settings: " + string.Join("; ", problems));
        if (settings.AzureConfigDir is { Length: > 0 } azureConfig)
            Environment.SetEnvironmentVariable("AZURE_CONFIG_DIR", azureConfig);

        using var rest = new RestClient(options: new RestClientOptions { Observer = trace ? new TextRestObserver(output) : null });
        var context = new ScenarioContext(settings, folder, rest, new AzureCliTokenProvider().WithCache(), output.WriteLine);
        foreach (var scenario in scenarios)
        {
            output.WriteLine($"== {scenario.Id} {scenario.Title}");
            try
            {
                await scenario.RunAsync(context, ct);
            }
            catch (AzureRestException e) when (e.Claims is not null)
            {
                output.WriteLine(e.Message);
                output.WriteLine($"Sign in again: az login --scope https://management.core.windows.net//.default --claims-challenge {e.Claims}");
                return 1;
            }

            // A failed verification makes the later scenarios meaningless.
            if (context.Failures > 0) break;
        }

        output.WriteLine(context.Failures == 0 ? "Done: all verifications passed." : $"Done: {context.Failures} verification(s) FAILED.");
        return context.Failures == 0 ? 0 : 1;
    }
}
