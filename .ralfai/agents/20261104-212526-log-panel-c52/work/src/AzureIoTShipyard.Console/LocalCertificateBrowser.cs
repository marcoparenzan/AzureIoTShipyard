using Spectre.Console;

namespace AzureIoTShipyard;

/// <summary>
/// Offre un browse console limitato al catalogo certificati esterno. Le chiavi
/// private non sono incluse fra le estensioni selezionabili.
/// </summary>
public sealed class LocalCertificateBrowser
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cer", ".crt", ".pem", ".pfx", ".p12"
    };

    private readonly IAnsiConsole _console;
    private readonly string _certificateRoot;

    public LocalCertificateBrowser(IAnsiConsole console, string configurationRoot)
    {
        _console = console;
        _certificateRoot = Path.Combine(configurationRoot, "certificates");
    }

    public string? Browse()
    {
        // SearchOption.AllDirectories include le directory timestamped create
        // dai diversi tentativi senza imporre all'utente di conoscerne il path.
        Directory.CreateDirectory(_certificateRoot);
        var files = Directory.EnumerateFiles(_certificateRoot, "*", SearchOption.AllDirectories)
            .Where(x => Extensions.Contains(Path.GetExtension(x)))
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (files.Length == 0)
        {
            _console.MarkupLine($"[yellow]Nessun certificato trovato in {Markup.Escape(_certificateRoot)}.[/]");
            return null;
        }

        const string manual = "⌨ Inserisci un percorso diverso";
        var choices = files.Append(manual).ToArray();
        var selected = _console.Prompt(new SelectionPrompt<string>()
            .Title("[yellow]Seleziona il certificato[/]")
            .PageSize(Math.Max(3, Math.Min(12, choices.Length)))
            .UseConverter(x => string.Equals(x, manual, StringComparison.Ordinal)
                ? x
                : Path.GetRelativePath(_certificateRoot, x))
            .AddChoices(choices));
        return string.Equals(selected, manual, StringComparison.Ordinal) ? null : selected;
    }
}
