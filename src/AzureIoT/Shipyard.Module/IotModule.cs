using DotNetAzureHarness.Operations;
using Shipyard.Scenarios;

namespace Shipyard.Module;

/// <summary>
/// The scenarios as operations. A scenario works on a project folder under the configuration root, whose
/// <c>settings.json</c> names the Azure resources: nothing here duplicates what a scenario does.
/// </summary>
public sealed class IotModule : IHarnessModule
{
    private const string ProjectKey = "iot.project";
    private const string ProjectGroup = "IoT project";

    private static readonly Dictionary<string, NameRule> Rules = new NameRule[]
    {
        new("resourceGroup", "{project}{env}{region}") { MaxLength = 90, RegionKey = "iot.location" },
        new("hubName", "{project}hub{env}{region}") { MaxLength = 50, RegionKey = "iot.location" },
        new("dpsName", "{project}dps{env}{region}") { MaxLength = 64, RegionKey = "iot.location" },
        new("adrNamespace", "{project}adr{env}{region}") { RegionKey = "iot.location" },
        new("issuingCa", "{project}ica{env}{region}") { RegionKey = "iot.location" },
        new("certificatePolicy", "{project}cp{env}{region}") { RegionKey = "iot.location" },
    }.ToDictionary(r => r.Kind, StringComparer.Ordinal);

    private readonly string configRoot;
    private readonly INamingConvention naming;

    /// <summary>The module on <see cref="DefaultConfigRoot"/>.</summary>
    public IotModule() : this(DefaultConfigRoot)
    {
    }

    /// <summary>The module on another configuration root.</summary>
    /// <param name="configRoot">Where the projects are.</param>
    /// <param name="naming">The naming convention; default: the templates, changed by <c>naming.json</c> in the configuration root.</param>
    public IotModule(string configRoot, INamingConvention? naming = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configRoot);
        this.configRoot = configRoot;
        this.naming = naming ?? new TemplateNaming(Path.Combine(configRoot, "naming.json"));
        Operations = [Show(), Save(), Suggest(), .. ScenarioCatalog.All.Select(Run)];
    }

    /// <summary><c>AZURE_IOT_SHIPYARD_CONFIG_PATH</c>, else <c>S:\</c>, else the user profile: as the other front ends.</summary>
    public static string DefaultConfigRoot =>
        Environment.GetEnvironmentVariable("AZURE_IOT_SHIPYARD_CONFIG_PATH") is { Length: > 0 } custom ? custom
        : Directory.Exists(@"S:\") ? @"S:\"
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AzureIoTShipyard");

    /// <inheritdoc />
    public string Id => "iot";

    /// <inheritdoc />
    public string Title => "Azure IoT";

    /// <inheritdoc />
    public IReadOnlyList<HarnessOperation> Operations { get; }

    private OperationParameter Project() => new(ProjectKey, "Project")
    {
        Default = "shy-infra",
        Help = "A folder under " + Path.Combine(configRoot, "scenarios"),
        Suggest = (_, _) =>
        {
            var root = Path.Combine(configRoot, "scenarios");
            IReadOnlyList<string> names = Directory.Exists(root)
                ? [.. Directory.EnumerateDirectories(root).Where(d => File.Exists(Path.Combine(d, "settings.json"))).Select(d => Path.GetFileName(d)).Order(StringComparer.OrdinalIgnoreCase)]
                : [];
            return Task.FromResult(names);
        },
    };

    private string Folder(OperationContext c) => ScenarioSettings.Folder(configRoot, c[ProjectKey]);

    private HarnessOperation Show() => new()
    {
        Id = "iot.settings.show", Group = ProjectGroup, Title = "Show project settings",
        Description = "Lists the Azure names the scenarios of the project work on.",
        Parameters = [Project()],
        RunAsync = (c, _) =>
        {
            var s = ScenarioSettings.Load(Folder(c));
            c.Log($"resource group      {s.ResourceGroup} ({s.Location})");
            c.Log($"IoT Hub / DPS       {s.HubName} / {s.DpsName}");
            c.Log($"ADR namespace       {s.AdrNamespace}");
            c.Log($"issuing CA / policy {s.IssuingCa} / {s.CertificatePolicy}");
            c.Log($"prefix / fleet      {s.NamePrefix} / {s.Group}, device {s.DeviceId}");
            c.Log($"Fabric workspace    {s.FabricWorkspace ?? "(none)"}");
            var other = string.Equals(s.SubscriptionId, c.SubscriptionId, StringComparison.OrdinalIgnoreCase) ? "" : " It belongs to another subscription than the chosen one.";
            return Task.FromResult((s.Problems() is { Count: > 0 } p ? "Incomplete: " + string.Join("; ", p) + "." : "Settings are complete.") + other);
        },
    };

    private HarnessOperation Save()
    {
        // Keys of their own: a resource group typed for a network operation must not change a project by accident.
        (string Property, string Label)[] fields =
        [
            ("resourceGroup", "Resource group"), ("location", "Region"), ("hubName", "IoT Hub"), ("dpsName", "Device Provisioning Service"),
            ("adrNamespace", "ADR namespace"), ("issuingCa", "Issuing CA"), ("certificatePolicy", "Certificate policy"),
            ("namePrefix", "Name prefix"), ("group", "Device fleet"), ("fabricWorkspace", "Fabric workspace"),
        ];
        return new HarnessOperation
        {
            Id = "iot.settings.save", Group = ProjectGroup, Title = "Save project settings",
            Description = "Creates the project, or changes the fields you fill in. Empty fields keep their value. The subscription is the chosen one.",
            Parameters = [Project(), .. fields.Select(f => new OperationParameter("iot." + f.Property, f.Label) { Required = false, Naming = Rules.GetValueOrDefault(f.Property) })],
            RunAsync = (c, _) =>
            {
                var folder = Folder(c);
                var current = File.Exists(Path.Combine(folder, "settings.json")) ? ScenarioSettings.Load(folder) : new ScenarioSettings();
                var changes = fields.Where(f => c.Optional("iot." + f.Property) is not null)
                    .ToDictionary(f => f.Property, f => c.Optional("iot." + f.Property)!);
                var updated = current.With(changes) with { SubscriptionId = c.SubscriptionId };
                updated.Save(folder);
                return Task.FromResult(updated.Problems() is { Count: > 0 } p ? "Saved. Still incomplete: " + string.Join("; ", p) + "." : "Saved.");
            },
        };
    }

    private HarnessOperation Suggest() => new()
    {
        Id = "iot.settings.suggest", Group = ProjectGroup, Title = "Suggest resource names",
        Description = "Fills the empty names of the project with the naming convention and saves them. Names already there are kept. "
            + "The templates can be changed in " + Path.Combine(configRoot, "naming.json"),
        Parameters =
        [
            Project(), new(NamingKeys.Project, "Name to compose from"),
            new(NamingKeys.Environment, "Environment") { Required = false, Default = "dev" },
            new("iot.location", "Region") { Required = false, Default = "uksouth" },
        ],
        RunAsync = (c, _) =>
        {
            var folder = Folder(c);
            var current = File.Exists(Path.Combine(folder, "settings.json")) ? ScenarioSettings.Load(folder) : new ScenarioSettings { Location = c.Optional("iot.location") ?? "uksouth" };
            var parts = new NameParts(c[NamingKeys.Project], c.Optional(NamingKeys.Environment) ?? "", current.Location);
            (string Property, string Value)[] names =
            [
                ("resourceGroup", current.ResourceGroup), ("hubName", current.HubName), ("dpsName", current.DpsName),
                ("adrNamespace", current.AdrNamespace), ("issuingCa", current.IssuingCa), ("certificatePolicy", current.CertificatePolicy),
            ];
            var added = names.Where(n => string.IsNullOrWhiteSpace(n.Value)).ToDictionary(n => n.Property, n => naming.Suggest(Rules[n.Property], parts));
            foreach (var (property, value) in added)
                c.Log($"{property,-20} {value}");
            (current.With(added) with { SubscriptionId = c.SubscriptionId }).Save(folder);
            return Task.FromResult(added.Count == 0 ? "Nothing to suggest: every name is already there." : $"{added.Count} name(s) saved.");
        },
    };

    private HarnessOperation Run(Scenario scenario) => new()
    {
        Id = "iot." + scenario.Id.ToLowerInvariant(),
        Group = GroupOf(scenario.Id),
        Title = $"{scenario.Id} · {scenario.Title}",
        Description = string.Join(" ", scenario.Steps.Select(s => char.ToUpperInvariant(s[0]) + s[1..] + ".")),
        Confirmation = scenario.Id switch
        {
            "S0" => "The IoT Hub and the Device Provisioning Service are billed until you delete them.",
            "S15" => "It uses Fabric capacity and creates an Eventhouse that keeps data.",
            _ => ScenarioRunner.IsDestructive(scenario.Id) ? "It deletes resources or makes device certificates stop working." : null,
        },
        Parameters = [Project()],
        RunAsync = async (c, ct) =>
        {
            var folder = Folder(c);
            var settings = ScenarioSettings.Load(folder);
            if (!string.Equals(settings.SubscriptionId, c.SubscriptionId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"The project '{c[ProjectKey]}' belongs to another subscription: choose it, or save the project settings.");
            var failures = await ScenarioRunner.RunAsync(folder, [scenario.Id], c.Log, c.Arm.Rest, c.Tokens, ct);
            return failures == 0 ? $"{scenario.Id}: all verifications passed." : throw new InvalidOperationException($"{scenario.Id}: {failures} verification(s) failed, see the log.");
        },
    };

    private static string GroupOf(string id) => id switch
    {
        "S0" or "S1" or "S100" => "Infrastructure",
        "S2" or "S3" or "S4" or "S6" or "S7" or "S8" or "S9" or "S99" => "Device certificates",
        "S15" or "S98" => "Fabric",
        _ => "Devices and uses",
    };
}
