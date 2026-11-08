using System.Diagnostics;
using Spectre.Console;

namespace AzureIoTShipyard;

/// <summary>
/// Traduce una ExecutionRequest in processi PowerShell sequenziali, inoltrando
/// parametri come ambiente e preservando output didattico ed exit code.
/// </summary>
public sealed class ProcessRunner
{
    private readonly IAnsiConsole _console;
    private readonly string _configurationRoot;

    public ProcessRunner(IAnsiConsole console, string configurationRoot)
    {
        _console = console;
        _configurationRoot = configurationRoot;
    }

    public async Task<int> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken)
    {
        // Gli step vengono eseguiti nello stesso ordine prodotto dalla risoluzione
        // delle dipendenze; il primo errore interrompe la procedura.
        var executable = request.DryRun ? "pwsh" : FindPowerShell();
        for (var index = 0; index < request.Steps.Count; index++)
        {
            var step = request.Steps[index];
            var scriptPath = Path.GetFullPath(Path.Combine(request.Procedure.BaseDirectory, step.Script));
            if (!request.GuideAlreadyRendered)
                RenderGuide(request, step, index + 1, request.Steps.Count, scriptPath);
            if (request.Guided && !request.DryRun)
            {
                // La pausa e per step, non una conferma dell'intera procedura.
                _console.Prompt(new TextPrompt<string>("[cyan]Premi Invio per eseguire questo step[/]").AllowEmpty());
            }
            _console.Write(new Rule($"[bold yellow]{Markup.Escape(step.Id)} · {Markup.Escape(step.Name)}[/]").RuleStyle("blue"));

            if (request.DryRun)
            {
                // Il dry-run valida e rende visibile il comando senza avviare
                // PowerShell; non promette di simulare le API Azure.
                var extraArguments = step.Arguments.Count == 0 ? string.Empty : " " + string.Join(" ", step.Arguments.Select(Markup.Escape));
                _console.MarkupLine($"[grey]DRY-RUN[/] {Markup.Escape(executable)} -NoProfile -File {Markup.Escape(scriptPath)}{extraArguments}");
                continue;
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = request.Procedure.BaseDirectory
            };
            foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath })
                startInfo.ArgumentList.Add(argument);
            foreach (var argument in step.Arguments) startInfo.ArgumentList.Add(argument);

            foreach (var parameter in request.Procedure.Parameters)
            {
                // Il manifest e l'unica mappa fra ID logico e variabile usata
                // dallo script; i segreti restano nell'ambiente del figlio.
                if (request.Values.TryGetValue(parameter.Id, out var value))
                {
                    startInfo.Environment[parameter.EnvironmentVariable] = value;
                }
            }
            startInfo.Environment["SHIPYARD_SUPPRESS_SCRIPT_GUIDE"] = "1";
            // Lo script comune usa lo stesso root per artefatti e log.
            startInfo.Environment[ConfigurationStore.EnvironmentVariable] = _configurationRoot;

            using var process = new Process { StartInfo = startInfo };
            process.OutputDataReceived += (_, eventArgs) => WriteLine(eventArgs.Data, "silver");
            process.ErrorDataReceived += (_, eventArgs) => WriteLine(eventArgs.Data, "red");

            if (!process.Start()) throw new InvalidOperationException($"Impossibile avviare {executable}.");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(cancellationToken);

            if (process.ExitCode != 0)
            {
                _console.MarkupLine($"[bold red]Step interrotto (exit code {process.ExitCode}).[/]");
                return process.ExitCode;
            }

            _console.MarkupLine("[green]✓ completato[/]");
        }

        return 0;
    }

    private void RenderGuide(ExecutionRequest request, ProcedureStep step, int index, int total, string scriptPath)
    {
        // I parametri condizionali non applicabili vengono esclusi anche dalla
        // guida, così la scheda coincide con le decisioni effettive.
        var details = new Table().Border(TableBorder.None).HideHeaders();
        details.AddColumn(new TableColumn(string.Empty).NoWrap());
        details.AddColumn(new TableColumn(string.Empty));
        details.AddRow("[bold cyan]Obiettivo[/]", Markup.Escape(step.Description));
        details.AddRow("[bold cyan]Risultato atteso[/]", Markup.Escape(step.ExpectedResult ?? "Lo step termina senza errori e la risorsa risulta verificabile."));
        details.AddRow("[bold cyan]Script[/]", Markup.Escape(Path.GetRelativePath(request.Procedure.BaseDirectory, scriptPath)));

        var parameters = request.Procedure.Parameters
            .Where(x => step.Parameters.Contains(x.Id, StringComparer.OrdinalIgnoreCase))
            .Where(x => x.When is null || (request.Values.TryGetValue(x.When.Parameter, out var controllingValue)
                && string.Equals(controllingValue, x.When.Value, StringComparison.OrdinalIgnoreCase)))
            .Select(x => $"{x.Label} = {(x.Secret ? "***" : request.Values.GetValueOrDefault(x.Id, x.Default ?? "(vuoto)"))}")
            .Select(Markup.Escape);
        details.AddRow("[bold cyan]Parametri[/]", string.Join("\n", parameters));
        if (step.Tips.Count > 0)
        {
            details.AddRow("[bold cyan]Nota docente[/]", string.Join("\n", step.Tips.Select(x => "• " + Markup.Escape(x))));
        }

        _console.Write(new Panel(details)
            .Header($"[white on blue] GUIDA {index}/{total} · {Markup.Escape(step.Name)} [/]")
            .Border(BoxBorder.Double)
            .BorderColor(Color.Blue));
    }

    private void WriteLine(string? value, string color)
    {
        if (value is not null) _console.MarkupLine($"[{color}]{Markup.Escape(value)}[/]");
    }

    private static string FindPowerShell()
    {
        // pwsh e preferito; Windows PowerShell resta fallback per host legacy.
        foreach (var candidate in new[] { "pwsh", "powershell.exe", "powershell" })
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(candidate, "-NoLogo -NoProfile -Command exit")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                process?.WaitForExit(3000);
                if (process?.ExitCode == 0) return candidate;
            }
            catch { /* Try the next executable. */ }
        }

        throw new InvalidOperationException("PowerShell non trovato (pwsh o powershell.exe).");
    }
}
