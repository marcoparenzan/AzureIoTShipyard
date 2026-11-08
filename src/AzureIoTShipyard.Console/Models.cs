using System.Text.Json.Serialization;

namespace AzureIoTShipyard;

/// <summary>Descrizione runtime di una implementazione tecnologica.</summary>
public sealed class ProcedureManifest
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string Technology { get; init; }
    public string? Documentation { get; init; }
    public List<ProcedureParameter> Parameters { get; init; } = [];
    public List<ProcedureStep> Steps { get; init; } = [];
    /// <summary>Posizione nella sequenza delle procedure (RG, ADR, Hub, Device, Network, VM, Kubernetes, AIO...). Assente = in coda.</summary>
    public int Order { get; init; } = int.MaxValue;
    /// <summary>Step eseguiti sempre prima di ogni operazione (login, provider): non sono una scelta dell'utente.</summary>
    public List<string> Preamble { get; init; } = [];
    /// <summary>Funzionalita' alternative: se presenti l'utente ne sceglie una sola. Vuoto = modalita' legacy a checklist di step.</summary>
    public List<ProcedureOperation> Operations { get; init; } = [];

    [JsonIgnore]
    public required string ManifestPath { get; init; }

    [JsonIgnore]
    public string BaseDirectory => Path.GetDirectoryName(ManifestPath)!;
}

public sealed class ProcedureParameter
{
    // I metadati guidano sia il prompt sia il contratto tramite variabile
    // d'ambiente passato al processo figlio.
    public required string Id { get; init; }
    public required string Label { get; init; }
    public required string EnvironmentVariable { get; init; }
    public string? Description { get; init; }
    public string? Default { get; init; }
    public bool Required { get; init; } = true;
    public bool Secret { get; init; }
    // Forza la riconferma di risorse volatili, per esempio DPS/enrollment,
    // anche quando l'utente riutilizza gli ultimi default.
    public bool AlwaysPrompt { get; init; }
    public string? Browse { get; init; }
    public List<string> Choices { get; init; } = [];
    public ParameterCondition? When { get; init; }
}

public sealed class ParameterCondition
{
    // Il modello mantiene condizioni semplici e dichiarative: uguaglianza fra
    // un parametro di controllo e il valore richiesto.
    public required string Parameter { get; init; }
    public required string Value { get; init; }
}

public sealed class ProcedureStep
{
    // Description/ExpectedResult/Tips alimentano la scheda tutorial; Script,
    // Arguments e Parameters alimentano invece l'esecuzione.
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public string? ExpectedResult { get; init; }
    public List<string> Tips { get; init; } = [];
    public required string Script { get; init; }
    public List<string> Arguments { get; init; } = [];
    public List<string> Parameters { get; init; } = [];
    public List<string> DependsOn { get; init; } = [];
    public bool Destructive { get; init; }
    public bool Optional { get; init; }
}

/// <summary>Snapshot immutabile consegnato al runner per una esecuzione.</summary>
public sealed record ExecutionRequest(
    ProcedureManifest Procedure,
    IReadOnlyList<ProcedureStep> Steps,
    IReadOnlyDictionary<string, string> Values,
    bool DryRun,
    bool Guided,
    bool GuideAlreadyRendered = false);

/// <summary>
/// Funzionalita' alternativa di una procedura. Compone una o piu' azioni (id di step esistenti)
/// eseguite in sequenza; le dipendenze degli step vengono risolte come per la selezione manuale.
/// </summary>
public sealed class ProcedureOperation
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public string? ExpectedResult { get; init; }
    public List<string> Tips { get; init; } = [];
    public required List<string> Actions { get; init; }
    public bool Destructive { get; init; }
}

/// <summary>Contesto Azure condiviso da tutte le procedure di un progetto (valori vuoti = non impostato).</summary>
/// <remarks>TenantName e SubscriptionName sono solo etichette di visualizzazione, note quando il valore e' stato scelto con Sfoglia.</remarks>
public sealed record ProjectContext(string Tenant = "", string Subscription = "", string Environment = "", string EnvironmentKey = "", string TenantName = "", string SubscriptionName = "");
