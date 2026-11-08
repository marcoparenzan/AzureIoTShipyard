namespace AzureIoTShipyard;

/// <summary>
/// Rappresenta le opzioni della console e implementa un parser intenzionalmente
/// piccolo, senza dipendenze ulteriori rispetto a Spectre.Console.
/// </summary>
public sealed class CommandLineOptions
{
    public bool Help { get; private set; }
    public bool List { get; private set; }
    public bool NonInteractive { get; private set; }
    public bool DryRun { get; private set; }
    public bool Guided { get; private set; }
    public string? Root { get; private set; }
    public string? ConfigPath { get; private set; }
    public string? ProcedureId { get; private set; }
    public string? Technology { get; private set; }
    public string? StepId { get; private set; }
    public bool AllSteps { get; private set; }
    public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static CommandLineOptions Parse(string[] args)
    {
        // Il parser avanza manualmente l'indice: le opzioni con valore usano
        // Next, mentre i flag modificano direttamente il risultato.
        var result = new CommandLineOptions();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "-h" or "--help": result.Help = true; break;
                case "--list": result.List = true; break;
                case "--non-interactive": result.NonInteractive = true; break;
                case "--dry-run": result.DryRun = true; break;
                case "--guided": result.Guided = true; break;
                case "--all": result.AllSteps = true; break;
                case "--root": result.Root = Next(args, ref i, "--root"); break;
                case "--config-path": result.ConfigPath = Next(args, ref i, "--config-path"); break;
                case "--run": result.ProcedureId = Next(args, ref i, "--run"); break;
                case "--technology": result.Technology = Next(args, ref i, "--technology"); break;
                case "--step": result.StepId = Next(args, ref i, "--step"); break;
                case "--set":
                    // Si divide soltanto sul primo '=' per consentire valori
                    // che contengono a loro volta il carattere di uguaglianza.
                    var pair = Next(args, ref i, "--set");
                    var separator = pair.IndexOf('=');
                    if (separator < 1) throw new ArgumentException("--set richiede chiave=valore");
                    result.Values[pair[..separator]] = pair[(separator + 1)..];
                    break;
                default: throw new ArgumentException($"Argomento sconosciuto: {args[i]}");
            }
        }

        if (result.AllSteps && result.StepId is not null) throw new ArgumentException("Usare --all oppure --step, non entrambi.");
        return result;
    }

    private static string Next(string[] args, ref int index, string option)
    {
        // Centralizza la diagnostica per tutte le opzioni che richiedono valore.
        if (++index >= args.Length) throw new ArgumentException($"Valore mancante per {option}");
        return args[index];
    }
}
