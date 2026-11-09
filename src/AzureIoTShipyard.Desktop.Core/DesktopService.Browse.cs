using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AzureIoTShipyard.Desktop.Core;

public sealed partial class DesktopService
{
    private const string JsonPrefix = "__AZURE_IOT_SHIPYARD_JSON__";
    private static readonly Dictionary<string, string> ResourceTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["azureresources"] = "",
        ["azurevirtualnetwork"] = "Microsoft.Network/virtualNetworks",
        ["azurevirtualmachine"] = "Microsoft.Compute/virtualMachines",
        ["azureiothub"] = "Microsoft.Devices/IotHubs",
        ["azuredps"] = "Microsoft.Devices/provisioningServices",
        ["azuremanagedidentity"] = "Microsoft.ManagedIdentity/userAssignedIdentities",
        ["azureaioinstance"] = "Microsoft.IoTOperations/instances",
        ["azureadrnamespace"] = "Microsoft.DeviceRegistry/namespaces",
        ["azureadrnamespaceid"] = "Microsoft.DeviceRegistry/namespaces",
        ["azureadrschemaregistry"] = "Microsoft.DeviceRegistry/schemaRegistries"
    };

    public async Task<IReadOnlyList<ResourceChoice>> BrowseAsync(string kind, IReadOnlyDictionary<string, string> values, Action<string> log, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var source = kind.ToLowerInvariant();
        var normalized = new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase);
        var project = SnapshotProject();
        using var output = new RunLog(project.Path, log, Procedures.SelectMany(p => SecretValues(p, normalized)));
        try
        {
            if (source == "configurationcertificate")
            {
                var root = Path.Combine(project.Path, "certificates");
                var extensions = new HashSet<string>([".cer", ".crt", ".pem", ".pfx", ".p12"], StringComparer.OrdinalIgnoreCase);
                var files = new List<ResourceChoice>();
                // Do not follow links into other projects (including nested certificate links).
                void Walk(string directory)
                {
                    token.ThrowIfCancellationRequested();
                    foreach (var path in Directory.EnumerateFileSystemEntries(directory))
                    {
                        token.ThrowIfCancellationRequested();
                        if (IsLink(path)) continue;
                        if (Directory.Exists(path)) Walk(path);
                        else if (extensions.Contains(Path.GetExtension(path))) files.Add(new(Path.GetRelativePath(root, path), path));
                    }
                }
                Walk(root);
                output.Write($"Certificati disponibili: {files.Count}");
                return files.OrderBy(f => f.Label, StringComparer.OrdinalIgnoreCase).ToArray();
            }

            if (source == "wsldistribution")
            {
                // Local only: wsl.exe lists the installed distributions and the installable ones; no Azure login is involved.
                async Task<(bool Ok, string Text)> Wsl(params string[] args)
                {
                    if (!OperatingSystem.IsWindows()) return (false, "");
                    try
                    {
                        var info = NewProcess(FindExecutable(["wsl.exe"]));
                        info.StandardOutputEncoding = null; info.StandardErrorEncoding = null;
                        info.Environment["WSL_UTF8"] = "1";
                        foreach (var arg in args) info.ArgumentList.Add(arg);
                        using var process = Process.Start(info)!;
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(30));
                        using var buffer = new MemoryStream();
                        try { await process.StandardOutput.BaseStream.CopyToAsync(buffer, timeout.Token); await process.WaitForExitAsync(timeout.Token); }
                        catch (OperationCanceledException) { try { process.Kill(true); } catch { } token.ThrowIfCancellationRequested(); return (false, ""); }
                        return (process.ExitCode == 0, WslDistributions.Decode(buffer.ToArray()));
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception e) { output.Write("wsl.exe non disponibile: " + e.Message); return (false, ""); }
                }
                var installed = await Wsl("--list", "--quiet");
                var online = await Wsl("--list", "--online");
                var distributions = WslDistributions.Build(installed.Ok ? installed.Text : "", online.Ok ? online.Text : "", installed.Ok || online.Ok);
                output.Write($"Distribuzioni WSL: {distributions.Count}" + (installed.Ok || online.Ok ? "" : " (WSL non risponde: elenco predefinito, WSL verrà installato con la distribuzione)"));
                return distributions;
            }

            if (!ResourceTypes.ContainsKey(source) && source is not ("azuretenant" or "azuresubscription" or "azureresourcegroup" or "azurelocation" or "azureadriothubpreviewlocation" or "azuredpsenrollmentgroup" or "azuresubnet" or "azuretagged" or "azurevmsize" or "azurevmimage"))
                throw new InvalidDataException($"Sorgente browse non supportata: {kind}");
            // Validate prerequisites before starting any login process.
            if (source == "azuresubscription") _ = Required(normalized, "tenantId");
            if (source is not ("azuretenant" or "azuresubscription")) _ = Required(normalized, "subscriptionId");
            if (source == "azuretagged") _ = Required(normalized, "__project");
            if (source is "azurevmsize" or "azurevmimage") _ = Required(normalized, "region");
            if (source == "azuresubnet") ValidateSubnetRequest(Required(normalized, "subscriptionId"), Required(normalized, "vnetId"));
            if (source == "azuredpsenrollmentgroup")
            {
                _ = Required(normalized, "dpsName"); _ = Required(normalized, "resourceGroup");
                async Task<ProcessResult> RunCli(IEnumerable<string> args, bool showOutput = false)
                {
                    var info = AzureCliInfo();
                    foreach (var arg in args) info.ArgumentList.Add(arg);
                    info.Environment[ConfigurationStore.EnvironmentVariable] = project.Path;
                    return await RunProcessAsync(info, output.Write, token, showOutput, captureOutput: true);
                }
                output.Write("Verifica sessione Azure CLI (DPS data-plane)...");
                var account = await RunCli(["account", "show", "--output", "json", "--only-show-errors"]);
                var tenant = normalized.GetValueOrDefault("tenantId");
                var needsLogin = account.Code != 0;
                if (!needsLogin && !string.IsNullOrWhiteSpace(tenant))
                {
                    using var context = JsonDocument.Parse(account.Stdout);
                    needsLogin = !string.Equals(Get(context.RootElement, "tenantId"), tenant, StringComparison.OrdinalIgnoreCase);
                }
                if (!needsLogin)
                {
                    // account show may be only cached metadata: also validate/refresh the ARM token.
                    var access = await RunCli(["account", "get-access-token", "--subscription", Required(normalized, "subscriptionId"), "--output", "none", "--only-show-errors"]);
                    needsLogin = access.Code != 0;
                }
                if (needsLogin)
                {
                    output.Write("Autenticazione Azure CLI tramite device-code: seguire le istruzioni nel log.");
                    var loginArgs = new List<string> { "login", "--use-device-code", "--output", "none" };
                    if (!string.IsNullOrWhiteSpace(tenant) && tenant.TrimStart().StartsWith('-')) throw new ArgumentException("Tenant non valido.");
                    if (!string.IsNullOrWhiteSpace(tenant)) loginArgs.AddRange(["--tenant", tenant]);
                    Check(await RunCli(loginArgs, true), "Login Azure CLI");
                }
                var response = await RunCli(["iot", "dps", "enrollment-group", "list", "--dps-name", Required(normalized, "dpsName"),
                    "--resource-group", Required(normalized, "resourceGroup"), "--subscription", Required(normalized, "subscriptionId"),
                    "--query", "[].{id:enrollmentGroupId}", "--output", "json", "--only-show-errors"]);
                Check(response, "Browse DPS enrollment group");
                using var document = JsonDocument.Parse(response.Stdout);
                return document.RootElement.EnumerateArray().Select(x => Get(x, "id")).Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                    .Select(x => new ResourceChoice(x!, x!, normalized["dpsName"])).ToArray();
            }

            var script = Path.Combine(_proceduresRoot, "_shared", "powershell", "Azure.Browse.ps1");
            if (!File.Exists(script)) throw new FileNotFoundException("Script browse Azure non trovato.", script);
            RejectLinks(script);
            async Task<string> RunBrowse(string operation, string? resourceType = null)
            {
                var info = PowerShellInfo(Path.GetDirectoryName(script)!);
                foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-File", script, "-Operation", operation }) info.ArgumentList.Add(arg);
                // EnsureLogin accepts no tenant: subsequent Subscriptions explicitly authenticates for the requested tenant.
                if (operation != "EnsureLogin")
                {
                    AddArgument(info, "-TenantId", normalized.GetValueOrDefault("tenantId"));
                    AddArgument(info, "-SubscriptionId", normalized.GetValueOrDefault("subscriptionId"));
                }
                AddArgument(info, "-ResourceType", resourceType);
                if (operation == "Subnets") AddArgument(info, "-VnetId", Required(normalized, "vnetId"));
                if (operation == "Tagged") AddArgument(info, "-Project", Required(normalized, "__project"));
                if (operation is "VmSizes" or "VmImages") AddArgument(info, "-Region", Required(normalized, "region"));
                info.Environment[ConfigurationStore.EnvironmentVariable] = project.Path;
                string? json = null;
                var result = await RunProcessAsync(info, line =>
                {
                    if (line.StartsWith(JsonPrefix, StringComparison.Ordinal)) json = line[JsonPrefix.Length..];
                    else output.Write(line); // Includes the device-code authentication prompt.
                }, token);
                Check(result, $"Browse Azure {operation}");
                return json ?? throw new InvalidOperationException("Lo script browse non ha restituito JSON delimitato.");
            }
            output.Write("Verifica sessione Azure PowerShell (device-code se necessario)...");
            using (var login = JsonDocument.Parse(await RunBrowse("EnsureLogin")))
                output.Write("Sessione Azure attiva: " + Get(login.RootElement.EnumerateArray().FirstOrDefault(), "accountName"));
            if (source is not ("azuretenant" or "azuresubscription") && !string.IsNullOrWhiteSpace(normalized.GetValueOrDefault("tenantId")))
            {
                // This operation establishes/refreshes the requested tenant before Set-AzContext.
                _ = await RunBrowse("Subscriptions");
            }
            var operation = source switch
            {
                "azuretenant" => "Tenants",
                "azuresubscription" => "Subscriptions",
                "azureresourcegroup" => "ResourceGroups",
                "azuresubnet" => "Subnets",
                "azuretagged" => "Tagged",
                "azurevmsize" => "VmSizes",
                "azurevmimage" => "VmImages",
                "azurelocation" or "azureadriothubpreviewlocation" => "Locations",
                _ => "Resources"
            };
            using var data = JsonDocument.Parse(await RunBrowse(operation, ResourceTypes.GetValueOrDefault(source)));
            var choices = new List<ResourceChoice>();
            // ADR resources referenced by another operation (AIO) live in the ADR resource group, possibly in another region.
            var resourceGroup = source is "azureadrnamespaceid" or "azureadrschemaregistry"
                ? normalized.GetValueOrDefault("adrResourceGroup") ?? normalized.GetValueOrDefault("resourceGroup")
                : normalized.GetValueOrDefault("resourceGroup");
            // The form's resourceGroup narrows the list by default; the caller can ask for every resource group (multi-RG projects).
            if (string.Equals(normalized.GetValueOrDefault("__allResourceGroups"), "true", StringComparison.OrdinalIgnoreCase)) resourceGroup = null;
            foreach (var item in data.RootElement.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                string? value, label, detail;
                switch (source)
                {
                    case "azuretenant":
                        value = Get(item, "tenantId"); label = Get(item, "displayName") ?? Get(item, "defaultDomain") ?? "Tenant"; detail = Get(item, "defaultDomain"); break;
                    case "azuresubscription":
                        value = Get(item, "id"); label = Get(item, "name") ?? "Subscription"; detail = Get(item, "state"); break;
                    case "azureresourcegroup":
                        value = label = Get(item, "name"); detail = Get(item, "location"); break;
                    case "azurelocation":
                    case "azureadriothubpreviewlocation":
                        value = Get(item, "name"); label = Get(item, "displayName") ?? value; detail = Get(item, "regionalDisplayName");
                        if (source == "azureadriothubpreviewlocation" && !new[] { "australiaeast", "japaneast", "centralus", "uksouth" }.Contains(value, StringComparer.OrdinalIgnoreCase)) continue;
                        break;
                    case "azurevmsize":
                    case "azurevmimage":
                        // Name = size or image URN; details = vCPU, memory and hourly cost (sizes) or OS, family and sku (images).
                        value = label = Get(item, "name"); detail = Get(item, "details");
                        break;
                    case "azuretagged":
                        // Details = "<type> · <location> · <module> · <environment> · <region> · <code>" (empty tags stay empty): read by the form to pick the right candidate.
                        value = Get(item, "id"); label = Get(item, "name");
                        detail = string.Join(" · ", new[] { "type", "location", "module", "environment", "region", "code" }.Select(k => Get(item, k) ?? ""));
                        break;
                    case "azuresubnet":
                        value = Get(item, "id"); label = Get(item, "name"); detail = Get(item, "addressPrefix");
                        var prefix = Required(normalized, "vnetId") + "/subnets/";
                        if (value is null || !value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                            || !ValidArmSegment(value[prefix.Length..]))
                            throw new InvalidDataException("Subnet ARM ID non valido nella risposta Azure.");
                        break;
                    default:
                        var id = Get(item, "id");
                        var parts = (id ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries);
                        var index = Array.FindIndex(parts, p => p.Equals("resourceGroups", StringComparison.OrdinalIgnoreCase));
                        detail = index >= 0 && index + 1 < parts.Length ? parts[index + 1] : "";
                        if (!string.IsNullOrWhiteSpace(resourceGroup) && !resourceGroup.Equals(detail, StringComparison.OrdinalIgnoreCase)) continue;
                        label = Get(item, "name"); value = source is "azureadrnamespaceid" or "azureresources" or "azurevirtualnetwork" or "azurevirtualmachine" ? id : label;
                        detail += " · " + Get(item, "type") + " · " + Get(item, "location"); break;
                }
                if (!string.IsNullOrWhiteSpace(value)) choices.Add(new(label ?? value, value, detail ?? ""));
            }
            return choices.DistinctBy(c => c.Value, StringComparer.OrdinalIgnoreCase).OrderBy(c => c.Label, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (OperationCanceledException) { output.Write("Browse cancellato; process tree terminato."); throw; }
        catch (Exception e) { output.Write($"Browse fallito: {e.Message}"); throw; }
    }

    private static bool ValidArmSegment(string value) => !string.IsNullOrWhiteSpace(value) && value is not ("." or "..")
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or '(' or ')');

    private static void ValidateSubnetRequest(string subscriptionId, string vnetId)
    {
        if (!Guid.TryParseExact(subscriptionId, "D", out _)) throw new ArgumentException("SubscriptionId deve essere un GUID.");
        var parts = vnetId.Split('/');
        if (parts.Length != 9 || parts[0] != "" || !parts[1].Equals("subscriptions", StringComparison.OrdinalIgnoreCase)
            || !parts[2].Equals(subscriptionId, StringComparison.OrdinalIgnoreCase)
            || !parts[3].Equals("resourceGroups", StringComparison.OrdinalIgnoreCase) || !ValidArmSegment(parts[4])
            || !parts[5].Equals("providers", StringComparison.OrdinalIgnoreCase)
            || !parts[6].Equals("Microsoft.Network", StringComparison.OrdinalIgnoreCase)
            || !parts[7].Equals("virtualNetworks", StringComparison.OrdinalIgnoreCase) || !ValidArmSegment(parts[8]))
            throw new ArgumentException("VnetId deve essere un ARM ID virtualNetwork della subscription selezionata.");
    }

    private static string Required(IReadOnlyDictionary<string, string> values, string id) =>
        values.TryGetValue(id, out var v) && !string.IsNullOrWhiteSpace(v)
            ? (v.TrimStart().StartsWith('-') ? throw new ArgumentException($"Valore non valido per '{id}': non può iniziare con '-'.") : v)
            : throw new ArgumentException($"Selezionare prima il parametro '{id}'.");
    private static string? Get(JsonElement element, string property) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var p) ? p.ToString() : null;
    private static void AddArgument(ProcessStartInfo info, string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        info.ArgumentList.Add(name); info.ArgumentList.Add(value);
    }
    private static ProcessStartInfo PowerShellInfo(string workingDirectory) => NewProcess(FindExecutable(OperatingSystem.IsWindows() ? ["pwsh.exe", "powershell.exe"] : ["pwsh"]), workingDirectory);
    private static ProcessStartInfo NewProcess(string fileName, string? workingDirectory = null) => new()
    {
        FileName = fileName, UseShellExecute = false, CreateNoWindow = true,
        RedirectStandardOutput = true, RedirectStandardError = true,
        WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory
    };
    private static string FindExecutable(string[] names)
    {
        var directories = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var name in names)
            foreach (var directory in directories)
            {
                var file = Path.Combine(directory.Trim('"'), name);
                if (File.Exists(file)) return file;
            }
        if (OperatingSystem.IsWindows() && names.Contains("powershell.exe"))
        {
            var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
            if (File.Exists(fallback)) return fallback;
        }
        throw new InvalidOperationException($"Eseguibile non trovato nel PATH: {string.Join(", ", names)}");
    }
    private static ProcessStartInfo AzureCliInfo()
    {
        if (!OperatingSystem.IsWindows()) return NewProcess(FindExecutable(["az"]));
        try { return NewProcess(FindExecutable(["az.exe"])); }
        catch (InvalidOperationException)
        {
            // Azure CLI MSI exposes az.cmd, which cannot be started without a command shell.
            // Launch its bundled Python directly with exactly the module arguments of az.cmd.
            var cmd = FindExecutable(["az.cmd"]);
            var directory = Path.GetDirectoryName(cmd)!;
            var python = new[] { Path.Combine(directory, "python.exe"), Path.GetFullPath(Path.Combine(directory, "..", "python.exe")), Path.GetFullPath(Path.Combine(directory, "..", "bin", "python.exe")) }.FirstOrDefault(File.Exists);
            if (python is null) throw new InvalidOperationException("Azure CLI az.cmd trovata ma Python bundled assente. Installare Azure CLI MSI o fornire az.exe nel PATH (nessuna shell viene avviata).");
            var info = NewProcess(python);
            foreach (var argument in new[] { "-I", "-B", "-m", "azure.cli" }) info.ArgumentList.Add(argument);
            return info;
        }
    }
    private sealed record ProcessResult(int Code, string Stdout);
    private static void Check(ProcessResult result, string operation)
    {
        if (result.Code != 0) throw new InvalidOperationException($"{operation} fallito (exit code {result.Code}). Consultare il log.");
    }
    private static async Task<ProcessResult> RunProcessAsync(ProcessStartInfo info, Action<string> log, CancellationToken token, bool showStdout = true, bool captureOutput = false)
    {
        token.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = info };
        if (!process.Start()) throw new InvalidOperationException($"Impossibile avviare {info.FileName}.");
        void Kill()
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { /* Exited concurrently. */ }
            catch (System.ComponentModel.Win32Exception) { /* Exited concurrently or OS disallows termination. */ }
        }
        using var cancellation = token.Register(Kill);
        var stdout = new StringBuilder();
        async Task Pump(StreamReader reader, bool isError)
        {
            try
            {
                while (await reader.ReadLineAsync() is { } line)
                {
                    if (!isError && captureOutput) stdout.AppendLine(line);
                    if (isError || showStdout) log(line);
                }
            }
            catch { Kill(); throw; }
        }
        try
        {
            await Task.WhenAll(Pump(process.StandardOutput, false), Pump(process.StandardError, true), process.WaitForExitAsync());
            token.ThrowIfCancellationRequested();
            return new(process.ExitCode, stdout.ToString());
        }
        catch { Kill(); await process.WaitForExitAsync(); throw; }
    }
}
