using AzureIoTShipyard;
using Spectre.Console;

// Composition root dell'applicazione: interpreta la CLI, individua il catalogo,
// inizializza la configurazione esterna e cede il controllo a ShipyardApp.
try
{
    // "scenario ..." runs the REST scenarios and does not need the PowerShell catalogue.
    if (args.Length > 0 && args[0] == "scenario")
    {
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
        return await ScenarioCommand.RunAsync(args[1..], Console.Out, cancel.Token);
    }

    var options = CommandLineOptions.Parse(args);
    var proceduresRoot = options.Root is not null
        ? Path.GetFullPath(options.Root)
        : FindProceduresRoot(AppContext.BaseDirectory, Environment.CurrentDirectory);
    var catalog = new ProcedureCatalog(proceduresRoot).Load();
    if (catalog.Count == 0) throw new InvalidOperationException($"Nessuna procedura trovata in {proceduresRoot}");

    var configuration = new ConfigurationStore(ConfigurationStore.ResolvePath(options.ConfigPath));
    var browseScript = Path.Combine(proceduresRoot, "_shared", "powershell", "Azure.Browse.ps1");
    var app = new ShipyardApp(AnsiConsole.Console, catalog, configuration, browseScript);
    return await app.RunAsync(options, CancellationToken.None);
}
catch (OperationCanceledException)
{
    AnsiConsole.MarkupLine("[yellow]Operazione annullata.[/]");
    return 130;
}
catch (Exception exception)
{
    AnsiConsole.MarkupLine($"[bold red]Errore:[/] {Markup.Escape(exception.Message)}");
    return 1;
}

static string FindProceduresRoot(params string[] starts)
{
    // La ricerca verso i parent rende lo stesso eseguibile utilizzabile da
    // dotnet run, dal publish self-contained e dai pacchetti copiati su VM.
    foreach (var start in starts)
    {
        var current = new DirectoryInfo(Path.GetFullPath(start));
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "procedures");
            if (Directory.Exists(candidate)) return candidate;
            current = current.Parent;
        }
    }
    return Path.Combine(Environment.CurrentDirectory, "procedures");
}
