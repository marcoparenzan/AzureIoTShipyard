using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Spectre.Console;

namespace AzureIoTShipyard;

/// <summary>
/// Adatta le sorgenti browse dichiarate nei manifest a selettori Spectre.Console.
/// Az PowerShell legge ARM; Azure CLI copre gli enrollment DPS data-plane.
/// </summary>
public sealed class AzureParameterBrowser
{
    private const string JsonPrefix = "__AZURE_IOT_SHIPYARD_JSON__";
    private const string IotHubType = "Microsoft.Devices/IotHubs";
    private const string DpsType = "Microsoft.Devices/provisioningServices";
    private const string ManagedIdentityType = "Microsoft.ManagedIdentity/userAssignedIdentities";
    private const string AioInstanceType = "Microsoft.IoTOperations/instances";
    private const string AdrNamespaceType = "Microsoft.DeviceRegistry/namespaces";
    private static readonly HashSet<string> AdrIotHubPreviewLocations = new(StringComparer.OrdinalIgnoreCase)
    {
        "australiaeast", "japaneast", "centralus", "uksouth"
    };

    private readonly IAnsiConsole _console;
    private readonly string _scriptPath;
    private bool _loginChecked;

    public AzureParameterBrowser(IAnsiConsole console, string scriptPath)
    {
        _console = console;
        _scriptPath = scriptPath;
    }

    public string? Browse(string source, IReadOnlyDictionary<string, string> values)
    {
        // Le stringhe del manifest sono un protocollo stabile: una sorgente non
        // riconosciuta fallisce, evitando un inserimento manuale inconsapevole.
        EnsureLogin();
        return source.ToLowerInvariant() switch
        {
            "azuretenant" => SelectTenant(),
            "azuresubscription" => SelectSubscription(Required(values, "tenantId")),
            "azureresourcegroup" => SelectResourceGroup(values),
            "azurelocation" => SelectLocation(values),
            "azureadriothubpreviewlocation" => SelectLocation(values, AdrIotHubPreviewLocations),
            "azureiothub" => SelectResource("IoT Hub", IotHubType, values, values.GetValueOrDefault("resourceGroup"), false),
            "azuredps" => SelectResource("Device Provisioning Service", DpsType, values, values.GetValueOrDefault("resourceGroup"), false),
            "azuredpsenrollmentgroup" => SelectDpsEnrollmentGroup(values),
            "azuremanagedidentity" => SelectResource("managed identity", ManagedIdentityType, values, values.GetValueOrDefault("resourceGroup"), false),
            "azureaioinstance" => SelectResource("istanza Azure IoT Operations", AioInstanceType, values, values.GetValueOrDefault("resourceGroup"), false),
            "azureadrnamespace" => SelectResource("namespace Azure Device Registry", AdrNamespaceType, values, values.GetValueOrDefault("resourceGroup"), false),
            "azureadrnamespaceid" => SelectResource("namespace Azure Device Registry", AdrNamespaceType, values, values.GetValueOrDefault("adrResourceGroup") ?? values.GetValueOrDefault("resourceGroup"), true),
            _ => throw new InvalidDataException($"Sorgente browse non supportata: {source}")
        };
    }

    private void EnsureLogin()
    {
        // Una sola verifica per sessione UI evita device-code ripetuti durante
        // la raccolta sequenziale di tenant, subscription e risorse.
        if (_loginChecked) return;
        if (!File.Exists(_scriptPath)) throw new FileNotFoundException("Script PowerShell per il browse Azure non trovato.", _scriptPath);

        _console.MarkupLine("[blue]Verifica sessione Azure PowerShell...[/]");
        var result = RunScript("EnsureLogin");
        using var document = JsonDocument.Parse(result);
        var context = document.RootElement.EnumerateArray().FirstOrDefault();
        var accountName = GetString(context, "accountName") ?? "utente Azure";
        _console.MarkupLine($"[green]Sessione attiva:[/] {Markup.Escape(accountName)}");
        _loginChecked = true;
    }

    private string? SelectTenant()
    {
        // Il valore restituito e sempre l'ID; nome e dominio sono solo contesto
        // umano e non vengono usati dagli script.
        using var document = JsonDocument.Parse(RunScript("Tenants"));
        var tenants = document.RootElement.EnumerateArray()
            .Select(x => new AzureChoice(
                GetString(x, "tenantId") ?? string.Empty,
                GetString(x, "displayName") ?? GetString(x, "defaultDomain") ?? "Tenant",
                GetString(x, "defaultDomain")))
            .Where(x => !string.IsNullOrWhiteSpace(x.Value))
            .DistinctBy(x => x.Value, StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return Select("tenant", tenants, x => $"{x.Name}{FormatDetail(x.Detail)}  ({x.Value})");
    }

    private string? SelectSubscription(string tenantId)
    {
        _console.MarkupLine("[blue]Caricamento subscription del tenant selezionato...[/]");
        using var document = JsonDocument.Parse(RunScript("Subscriptions", tenantId: tenantId));
        var subscriptions = document.RootElement.EnumerateArray()
            .Select(x => new AzureChoice(
                GetString(x, "id") ?? string.Empty,
                GetString(x, "name") ?? "Subscription",
                GetString(x, "state")))
            .Where(x => !string.IsNullOrWhiteSpace(x.Value))
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var selected = Select("subscription", subscriptions, x => $"{x.Name}{FormatDetail(x.Detail)}  ({x.Value})");
        // Allinea il contesto Az PowerShell per i browse successivi.
        if (selected is not null) RunScript("SetSubscription", tenantId, selected);
        return selected;
    }

    private string? SelectLocation(IReadOnlyDictionary<string, string> values, IReadOnlySet<string>? allowedLocations = null)
    {
        using var document = JsonDocument.Parse(RunScript(
            "Locations",
            values.GetValueOrDefault("tenantId"),
            Required(values, "subscriptionId")));
        var locations = document.RootElement.EnumerateArray()
            .Select(x => new AzureChoice(
                GetString(x, "name") ?? string.Empty,
                GetString(x, "displayName") ?? GetString(x, "name") ?? "Regione Azure",
                GetString(x, "regionalDisplayName")))
            .Where(x => !string.IsNullOrWhiteSpace(x.Value))
            .Where(x => allowedLocations is null || allowedLocations.Contains(x.Value))
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return Select("regione Azure", locations, x => $"{x.Name} · {x.Value}");
    }

    private string? SelectResourceGroup(IReadOnlyDictionary<string, string> values)
    {
        using var document = JsonDocument.Parse(RunScript(
            "ResourceGroups",
            values.GetValueOrDefault("tenantId"),
            Required(values, "subscriptionId")));
        var groups = document.RootElement.EnumerateArray()
            .Select(x => new AzureChoice(
                GetString(x, "name") ?? string.Empty,
                GetString(x, "name") ?? "Resource group",
                GetString(x, "location")))
            .Where(x => !string.IsNullOrWhiteSpace(x.Value))
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return Select("resource group", groups, x => $"{x.Name}{FormatDetail(x.Detail)}");
    }

    private string? SelectResource(string label, string resourceType, IReadOnlyDictionary<string, string> values, string? resourceGroup, bool returnId)
    {
        // ARM restituisce risorse dell'intera subscription; il filtro locale sul
        // resource group mantiene una sola implementazione dello script browse.
        using var document = JsonDocument.Parse(RunScript(
            "Resources",
            values.GetValueOrDefault("tenantId"),
            Required(values, "subscriptionId"),
            resourceType));
        var resources = document.RootElement.EnumerateArray()
            .Select(x => new
            {
                Name = GetString(x, "name") ?? string.Empty,
                Id = GetString(x, "id") ?? string.Empty,
                Group = ResourceGroupFromId(GetString(x, "id"))
            })
            .Where(x => !string.IsNullOrWhiteSpace(x.Name))
            .Where(x => string.IsNullOrWhiteSpace(resourceGroup) || string.Equals(x.Group, resourceGroup, StringComparison.OrdinalIgnoreCase))
            .Select(x => new AzureChoice(returnId ? x.Id : x.Name, x.Name, x.Group))
            .Where(x => !string.IsNullOrWhiteSpace(x.Value))
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return Select(label, resources, x => $"{x.Name}{FormatDetail(x.Detail)}");
    }

    private string? SelectDpsEnrollmentGroup(IReadOnlyDictionary<string, string> values)
    {
        // Gli enrollment sono data-plane e non compaiono in Azure Resource
        // Manager: per questo caso il browser usa l'estensione azure-iot.
        var dpsName = Required(values, "dpsName");
        var resourceGroup = Required(values, "resourceGroup");
        var subscriptionId = Required(values, "subscriptionId");
        var json = RunAzureCli([
            "iot", "dps", "enrollment-group", "list",
            "--dps-name", dpsName,
            "--resource-group", resourceGroup,
            "--subscription", subscriptionId,
            "--query", "[].{id:enrollmentGroupId}",
            "--output", "json",
            "--only-show-errors"
        ]);
        using var document = JsonDocument.Parse(json);
        var groups = document.RootElement.EnumerateArray()
            .Select(x => GetString(x, "id") ?? string.Empty)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .Select(x => new AzureChoice(x, x, dpsName))
            .ToList();
        return Select("enrollment group DPS", groups, x => $"{x.Name} · {x.Detail}");
    }

    private static string RunAzureCli(IEnumerable<string> arguments)
    {
        // ArgumentList preserva correttamente spazi e caratteri speciali senza
        // costruire una command line da reinterpretare dalla shell.
        var startInfo = new ProcessStartInfo
        {
            FileName = FindAzureCli(),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Azure CLI non avviabile.");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? $"Azure CLI exit code {process.ExitCode}." : error.Trim());
        return output;
    }

    private string RunScript(string operation, string? tenantId = null, string? subscriptionId = null, string? resourceType = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = FindPowerShell(),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-File", _scriptPath, "-Operation", operation })
            startInfo.ArgumentList.Add(argument);
        AddArgument(startInfo, "-TenantId", tenantId);
        AddArgument(startInfo, "-SubscriptionId", subscriptionId);
        AddArgument(startInfo, "-ResourceType", resourceType);

        try
        {
            using var process = new Process { StartInfo = startInfo };
            var errorLines = new ConcurrentQueue<string>();
            var jsonLines = new ConcurrentQueue<string>();
            // Lo script separa i dati JSON dal testo di login con un prefisso:
            // il device-code resta visibile, ma il parser riceve solo JSON.
            process.OutputDataReceived += (_, eventArgs) =>
            {
                if (string.IsNullOrWhiteSpace(eventArgs.Data)) return;
                if (eventArgs.Data.StartsWith(JsonPrefix, StringComparison.Ordinal))
                {
                    jsonLines.Enqueue(eventArgs.Data[JsonPrefix.Length..]);
                    return;
                }
                Console.WriteLine(eventArgs.Data);
            };
            process.ErrorDataReceived += (_, eventArgs) =>
            {
                if (string.IsNullOrWhiteSpace(eventArgs.Data)) return;
                errorLines.Enqueue(eventArgs.Data);
                Console.Error.WriteLine(eventArgs.Data);
            };
            if (!process.Start()) throw new InvalidOperationException("PowerShell non avviabile.");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.WaitForExit();
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                var error = string.Join(Environment.NewLine, errorLines);
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? $"PowerShell exit code {process.ExitCode}." : error.Trim());
            }
            if (!jsonLines.TryDequeue(out var json) || string.IsNullOrWhiteSpace(json))
                throw new InvalidOperationException("Lo script PowerShell non ha restituito dati JSON.");
            return json;
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            throw new InvalidOperationException("PowerShell non trovato. Impossibile eseguire il browse Azure.", exception);
        }
    }

    private string? Select(string label, List<AzureChoice> choices, Func<AzureChoice, string> converter)
    {
        if (choices.Count == 0)
        {
            _console.MarkupLine($"[yellow]Nessun {Markup.Escape(label)} trovato. Inserimento manuale.[/]");
            return null;
        }
        // L'opzione manuale e sempre presente: il browse aiuta ma non blocca
        // ambienti preview o risorse non ancora elencabili.
        var manual = new AzureChoice(string.Empty, "Inserisci manualmente", null, true);
        var selected = _console.Prompt(new SelectionPrompt<AzureChoice>()
            .Title($"[yellow]Seleziona {Markup.Escape(label)}[/]")
            .PageSize(Math.Clamp(choices.Count + 1, 3, 15))
            .MoreChoicesText("[grey](usa ↑/↓ per scorrere)[/]")
            .UseConverter(x => x.Manual ? "✎ Inserisci manualmente" : Markup.Escape(converter(x)))
            .AddChoices(choices.Append(manual)));
        return selected.Manual ? null : selected.Value;
    }

    private static string Required(IReadOnlyDictionary<string, string> values, string id) =>
        values.TryGetValue(id, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException($"Selezionare prima il parametro '{id}'.");

    private static void AddArgument(ProcessStartInfo startInfo, string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        startInfo.ArgumentList.Add(name);
        startInfo.ArgumentList.Add(value);
    }

    private static string FindPowerShell()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "pwsh.exe", "powershell.exe" } : new[] { "pwsh" };
        var directories = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var name in names)
        {
            var match = directories.Select(x => Path.Combine(x, name)).FirstOrDefault(File.Exists);
            if (match is not null) return match;
        }
        if (OperatingSystem.IsWindows())
        {
            var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
            if (File.Exists(fallback)) return fallback;
        }
        throw new InvalidOperationException("PowerShell non trovato.");
    }

    private static string FindAzureCli()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "az.cmd", "az.exe" } : new[] { "az" };
        var directories = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var name in names)
        {
            var match = directories.Select(x => Path.Combine(x, name)).FirstOrDefault(File.Exists);
            if (match is not null) return match;
        }
        throw new InvalidOperationException("Azure CLI non trovata. Impossibile elencare gli enrollment group DPS.");
    }

    private static string? GetString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
            ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString()
            : null;

    private static string? ResourceGroupFromId(string? id)
    {
        // Gli ARM ID sono case-insensitive e segmentati da '/'.
        if (string.IsNullOrWhiteSpace(id)) return null;
        var parts = id.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var index = Array.FindIndex(parts, x => string.Equals(x, "resourceGroups", StringComparison.OrdinalIgnoreCase));
        return index >= 0 && index + 1 < parts.Length ? parts[index + 1] : null;
    }

    private static string FormatDetail(string? value) => string.IsNullOrWhiteSpace(value) ? string.Empty : $" · {value}";
    private sealed record AzureChoice(string Value, string Name, string? Detail, bool Manual = false);
}
