using System.Reflection;
using Spectre.Console;

namespace AzureIoTShipyard;

/// <summary>
/// Orchestratore della UI e della CLI: seleziona procedure/step, risolve
/// dipendenze e parametri, salva default e delega l'esecuzione al runner.
/// </summary>
public sealed class ShipyardApp
{
    private readonly IAnsiConsole _console;
    private readonly IReadOnlyList<ProcedureManifest> _catalog;
    private readonly ProcessRunner _runner;
    private readonly AzureParameterBrowser _browser;
    private readonly LocalCertificateBrowser _certificateBrowser;
    private readonly ConfigurationStore _configuration;

    public ShipyardApp(IAnsiConsole console, IReadOnlyList<ProcedureManifest> catalog, ConfigurationStore configuration, string browseScript)
    {
        _console = console;
        _catalog = catalog;
        _runner = new ProcessRunner(console, configuration.RootPath);
        _browser = new AzureParameterBrowser(console, browseScript);
        _certificateBrowser = new LocalCertificateBrowser(console, configuration.RootPath);
        _configuration = configuration;
    }

    public async Task<int> RunAsync(CommandLineOptions options, CancellationToken cancellationToken)
    {
        // Le modalita informative hanno precedenza; la UI parte solo quando non
        // e stata richiesta una esecuzione esplicita.
        if (options.Help) { ShowHelp(); return 0; }
        if (options.List) { ShowCatalog(); return 0; }
        if (options.ProcedureId is not null) return await RunCommandAsync(options, cancellationToken);
        if (options.NonInteractive) throw new ArgumentException("--non-interactive richiede --run.");
        return await RunInteractiveAsync(cancellationToken);
    }

    private async Task<int> RunInteractiveAsync(CancellationToken cancellationToken)
    {
        // Il ciclo torna al catalogo dopo ogni procedura e termina soltanto con
        // la voce Esci o con la cancellazione del processo.
        while (true)
        {
            RenderCommander();
            var choices = _catalog.Select(x => new Choice(x, false)).Append(new Choice(null, true)).ToArray();
            var selected = _console.Prompt(new SelectionPrompt<Choice>()
                .Title("[yellow]Seleziona una procedura[/]")
                .PageSize(Math.Min(12, choices.Length))
                .HighlightStyle(new Style(Color.Black, Color.Cyan1))
                .UseConverter(x => x.Exit
                    ? "Esci"
                    : $"{Markup.Escape(x.Manifest!.Name)}  ({Markup.Escape(x.Manifest.Technology)})")
                .AddChoices(choices));

            if (selected.Exit) return 0;
            var procedure = selected.Manifest!;
            var stepChoices = new[] { new StepChoice(null, true, false) }
                .Concat(procedure.Steps.Select(x => new StepChoice(x, false, false)))
                .Append(new StepChoice(null, false, true))
                .ToArray();
            var stepChoice = _console.Prompt(new SelectionPrompt<StepChoice>()
                .Title($"[yellow]{Markup.Escape(procedure.Name)}[/] · scegli lo step")
                .PageSize(Math.Min(18, stepChoices.Length))
                .HighlightStyle(new Style(Color.Black, Color.Cyan1))
                .UseConverter(x => x.Back
                    ? "← Indietro"
                    : x.All
                        ? "▶ Esegui tutti gli step"
                        : $"{Markup.Escape(x.Step!.Id)}  {Markup.Escape(x.Step.Name)}")
                .AddChoices(stepChoices));

            if (stepChoice.Back) continue;
            var requestedSteps = stepChoice.All ? procedure.Steps.Where(x => !x.Optional).ToArray() : [stepChoice.Step!];
            // --all/UI all escludono intenzionalmente step opzionali e distruttivi
            // che non rappresentano il percorso principale.
            var steps = ExpandDependencies(procedure, requestedSteps);
            RenderPreparationGuide(procedure, steps);
            var savedValues = _configuration.Load(procedure);
            IReadOnlyDictionary<string, string> initialValues = savedValues;
            if (savedValues.Count > 0 && !_console.Confirm("Riutilizzare la configurazione salvata? (No = nuovo browse/inserimento)", true))
            {
                initialValues = new Dictionary<string, string>();
            }
            var values = PromptValues(procedure, steps, initialValues);
            _configuration.Save(procedure, values);
            if (steps.Any(x => x.Destructive) && !_console.Confirm("[red]La selezione contiene operazioni distruttive. Continuare?[/]", false)) continue;

            var exitCode = await _runner.ExecuteAsync(new ExecutionRequest(procedure, steps, values, false, true, true), cancellationToken);
            _console.MarkupLine(exitCode == 0 ? "[bold green]Procedura completata.[/]" : "[bold red]Procedura non completata.[/]");
            _console.Prompt(new TextPrompt<string>("Premi [cyan]Invio[/] per tornare al catalogo").AllowEmpty());
        }
    }

    private async Task<int> RunCommandAsync(CommandLineOptions options, CancellationToken cancellationToken)
    {
        // ID + tecnologia identificano una implementazione senza legare la CLI
        // alla struttura fisica delle cartelle.
        var candidates = _catalog.Where(x => string.Equals(x.Id, options.ProcedureId, StringComparison.OrdinalIgnoreCase));
        if (options.Technology is not null)
            candidates = candidates.Where(x => string.Equals(x.Technology, options.Technology, StringComparison.OrdinalIgnoreCase));
        var procedure = candidates.SingleOrDefault()
            ?? throw new ArgumentException($"Procedura non trovata o ambigua: {options.ProcedureId}");

        IReadOnlyList<ProcedureStep> steps;
        if (options.AllSteps) steps = procedure.Steps.Where(x => !x.Optional).ToArray();
        else if (options.StepId is not null)
            steps = [procedure.Steps.SingleOrDefault(x => string.Equals(x.Id, options.StepId, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"Step non trovato: {options.StepId}")];
        else throw new ArgumentException("Specificare --step <id> oppure --all.");
        steps = ExpandDependencies(procedure, steps);

        var knownIds = procedure.Parameters.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var configured = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in _configuration.Load(procedure).Where(x => knownIds.Contains(x.Key))) configured[pair.Key] = pair.Value;
        foreach (var pair in options.Values) configured[pair.Key] = pair.Value;
        var values = ResolveValues(procedure, steps, configured, options.NonInteractive);
        _configuration.Save(procedure, values);
        return await _runner.ExecuteAsync(new ExecutionRequest(procedure, steps, values, options.DryRun, options.Guided), cancellationToken);
    }

    private static IReadOnlyList<ProcedureStep> ExpandDependencies(ProcedureManifest procedure, IEnumerable<ProcedureStep> requestedSteps)
    {
        // Visita depth-first: ogni prerequisito viene inserito prima del consumer
        // e l'insieme added elimina duplicati condivisi.
        var byId = procedure.Steps.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ProcedureStep>();

        void Add(ProcedureStep step)
        {
            if (added.Contains(step.Id)) return;
            foreach (var dependency in step.DependsOn) Add(byId[dependency]);
            if (added.Add(step.Id)) result.Add(step);
        }

        foreach (var step in requestedSteps) Add(step);
        return result;
    }

    private Dictionary<string, string> ResolveValues(ProcedureManifest procedure, IReadOnlyList<ProcedureStep> steps, IReadOnlyDictionary<string, string> supplied, bool nonInteractive)
    {
        // In modalita non interattiva ogni parametro obbligatorio applicabile
        // deve provenire da configurazione, --set o default.
        var knownIds = procedure.Parameters.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unknownId = supplied.Keys.FirstOrDefault(x => !knownIds.Contains(x));
        if (unknownId is not null) throw new ArgumentException($"Parametro sconosciuto per '{procedure.Id}': {unknownId}");

        var requiredIds = steps.SelectMany(x => x.Parameters).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, string>(supplied, StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in procedure.Parameters.Where(x => requiredIds.Contains(x.Id)))
        {
            if (!IsParameterApplicable(parameter, result)) continue;
            if (!result.TryGetValue(parameter.Id, out var value) || string.IsNullOrWhiteSpace(value))
            {
                if (!string.IsNullOrWhiteSpace(parameter.Default)) result[parameter.Id] = parameter.Default;
                else if (nonInteractive && parameter.Required) throw new ArgumentException($"Parametro obbligatorio mancante: --set {parameter.Id}=...");
            }
        }

        return nonInteractive ? result : PromptValues(procedure, steps, result);
    }

    private Dictionary<string, string> PromptValues(ProcedureManifest procedure, IReadOnlyList<ProcedureStep> steps, IReadOnlyDictionary<string, string> initial)
    {
        // Si raccolgono solo i parametri referenziati dagli step espansi.
        var ids = steps.SelectMany(x => x.Parameters).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var needsAzureBrowse = procedure.Parameters.Any(x => ids.Contains(x.Id)
            && !string.IsNullOrWhiteSpace(x.Browse)
            && !string.Equals(x.Browse, "azureTenant", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(x.Browse, "azureSubscription", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(x.Browse, "configurationCertificate", StringComparison.OrdinalIgnoreCase));
        if (needsAzureBrowse)
        {
            if (procedure.Parameters.Any(x => string.Equals(x.Id, "tenantId", StringComparison.OrdinalIgnoreCase))) ids.Add("tenantId");
            if (procedure.Parameters.Any(x => string.Equals(x.Id, "subscriptionId", StringComparison.OrdinalIgnoreCase))) ids.Add("subscriptionId");
        }
        var result = new Dictionary<string, string>(initial, StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in procedure.Parameters.Where(x => ids.Contains(x.Id)))
        {
            if (!IsParameterApplicable(parameter, result)) continue;
            var hasExisting = result.TryGetValue(parameter.Id, out var existing) && !string.IsNullOrWhiteSpace(existing);
            // AlwaysPrompt distingue un default utile da una risorsa volatile
            // che deve essere riconfermata, come DPS o enrollment group.
            if (hasExisting && !parameter.AlwaysPrompt) continue;
            if (!string.IsNullOrWhiteSpace(parameter.Description))
                _console.MarkupLine($"[deepskyblue1]ℹ {Markup.Escape(parameter.Description)}[/]");
            if (!string.IsNullOrWhiteSpace(parameter.Browse))
            {
                string? selected = null;
                try
                {
                    selected = string.Equals(parameter.Browse, "configurationCertificate", StringComparison.OrdinalIgnoreCase)
                        ? _certificateBrowser.Browse()
                        : _browser.Browse(parameter.Browse, result);
                }
                catch (InvalidOperationException exception)
                {
                    _console.MarkupLine($"[yellow]Selezione non disponibile:[/] {Markup.Escape(exception.Message)}");
                    _console.MarkupLine("[grey]Proseguo con l'inserimento manuale.[/]");
                }
                if (!string.IsNullOrWhiteSpace(selected))
                {
                    result[parameter.Id] = selected;
                    continue;
                }
            }
            if (parameter.Choices.Count > 0)
            {
                result[parameter.Id] = _console.Prompt(new SelectionPrompt<string>()
                    .Title(Markup.Escape(parameter.Label)).AddChoices(parameter.Choices));
                continue;
            }

            var prompt = new TextPrompt<string>(Markup.Escape(parameter.Label));
            if (!parameter.Required) prompt.AllowEmpty();
            if (hasExisting) prompt.DefaultValue(existing!);
            else if (!string.IsNullOrWhiteSpace(parameter.Default)) prompt.DefaultValue(parameter.Default);
            if (parameter.Secret) prompt.Secret();
            result[parameter.Id] = _console.Prompt(prompt);
        }
        return result;
    }

    private static bool IsParameterApplicable(ProcedureParameter parameter, IReadOnlyDictionary<string, string> values)
    {
        // Una condizione non soddisfatta rende il parametro irrilevante: non si
        // richiede, non si valida e non compare nella guida.
        if (parameter.When is null) return true;
        return values.TryGetValue(parameter.When.Parameter, out var value)
            && string.Equals(value, parameter.When.Value, StringComparison.OrdinalIgnoreCase);
    }

    private void RenderPreparationGuide(ProcedureManifest procedure, IReadOnlyList<ProcedureStep> steps)
    {
        // Questa guida precede i prompt per permettere all'utente di capire le
        // conseguenze prima di scegliere i valori.
        var table = new Table().Border(TableBorder.None).HideHeaders();
        table.AddColumn(new TableColumn(string.Empty).NoWrap());
        table.AddColumn(new TableColumn(string.Empty));
        foreach (var step in steps)
        {
            var notes = step.Tips.Count == 0 ? string.Empty : "\n" + string.Join("\n", step.Tips.Select(x => $"• {Markup.Escape(x)}"));
            table.AddRow(
                $"[bold cyan]{Markup.Escape(step.Id)} · {Markup.Escape(step.Name)}[/]",
                $"{Markup.Escape(step.Description)}\n[grey]Risultato: {Markup.Escape(step.ExpectedResult ?? "completamento verificabile")}[/]{notes}");
        }
        _console.Write(new Panel(table)
            .Header($"[white on blue] GUIDA · {Markup.Escape(procedure.Name)} [/]")
            .Border(BoxBorder.Double)
            .BorderColor(Color.Blue));
        _console.MarkupLine("[grey]Ora scegli i parametri usati dagli step selezionati.[/]");
    }

    private void RenderCommander()
    {
        // Versione e revisione provengono dall'assembly, non da stringhe duplicate.
        _console.Clear();
        var assembly = typeof(ShipyardApp).Assembly;
        var version = assembly.GetName().Version;
        var versionText = version is null ? "sviluppo" : $"{version.Major}.{version.Minor}.{version.Build}";
        var revision = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(x => string.Equals(x.Key, "Revision", StringComparison.OrdinalIgnoreCase))?.Value ?? "locale";
        var heading = new Markup(
            $"[bold white]AZURE IOT SHIPYARD[/]\n" +
            $"[deepskyblue1]Console operativa per procedure Azure IoT[/]\n" +
            $"[grey]Versione {Markup.Escape(versionText)} · Revisione {Markup.Escape(revision)}[/]");
        _console.Write(new Panel(Align.Center(heading))
            .Border(BoxBorder.Double)
            .BorderColor(Color.Blue));
        _console.MarkupLine("[black on cyan] ↑↓ seleziona   Invio apri   Ctrl+C esci [/]");
        _console.MarkupLine($"[grey]Configurazione: {Markup.Escape(_configuration.RootPath)}[/]");
    }

    private void ShowCatalog()
    {
        var table = new Table().Border(TableBorder.Rounded)
            .AddColumn("Id").AddColumn("Procedura").AddColumn("Tecnologia").AddColumn("Step");
        foreach (var item in _catalog) table.AddRow(item.Id, item.Name, item.Technology, item.Steps.Count.ToString());
        _console.Write(table);
    }

    private void ShowHelp()
    {
        _console.MarkupLine("[bold cyan]Azure IoT Shipyard[/]");
        _console.WriteLine("Uso:");
        _console.WriteLine("  shipyard                         UI interattiva");
        _console.WriteLine("  shipyard --list");
        _console.WriteLine("  shipyard --run <id> --step <id> [--set chiave=valore]");
        _console.WriteLine("  shipyard --run <id> --all [--guided] [--non-interactive] [--dry-run]");
        _console.WriteLine("Opzioni: --config-path <cartella>, --technology powershell, --root <cartella>, --help");
    }

    private sealed record Choice(ProcedureManifest? Manifest, bool Exit);
    private sealed record StepChoice(ProcedureStep? Step, bool All, bool Back);
}
