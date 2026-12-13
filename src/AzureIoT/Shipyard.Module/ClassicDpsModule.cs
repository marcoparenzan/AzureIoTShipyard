using System.Text.RegularExpressions;
using DotNetAzureHarness.Operations;
using Shipyard.Scenarios;

namespace Shipyard.Module;

/// <summary>The classic DPS path (<see cref="ClassicDps"/>) as operations on a project folder.</summary>
public sealed partial class ClassicDpsModule : IHarnessModule
{
    private const string Group = "DPS without ADR";
    private const string ProjectKey = "classic.project";
    private const string DeviceKey = "classic.device";

    private readonly string configRoot;

    /// <summary>The module on <see cref="IotModule.DefaultConfigRoot"/>.</summary>
    public ClassicDpsModule() : this(IotModule.DefaultConfigRoot)
    {
    }

    /// <summary>The module on another configuration root.</summary>
    public ClassicDpsModule(string configRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configRoot);
        this.configRoot = configRoot;
        Operations =
        [
            Operation("classic.create", "1. Create hub and DPS, linked", "Creates the IoT Hub and the DPS when missing, links them and assigns you the data roles.",
                ClassicDps.CreateAsync, "The IoT Hub and the Device Provisioning Service are billed until you delete them."),
            Operation("classic.group", "2. CA and enrollment group", "Creates the project's CA once, verifies it on the DPS and creates the enrollment group.", ClassicDps.GroupAsync),
            Device(),
            Operation("classic.hub-ca", "4. Register the CA on the hub", "Optional: the hub verifies the same CA, with proof of possession.", ClassicDps.HubCaAsync),
            Operation("classic.check", "Check", "Reads hub, DPS, link and enrollment group. Nothing is changed.", ClassicDps.CheckAsync),
            Operation("classic.delete", "Delete hub and DPS", "Deletes the hub and the DPS this project created. The resource group and the local files stay.",
                ClassicDps.DeleteAsync, "It deletes the IoT Hub and the Device Provisioning Service of the project, with their devices."),
        ];
    }

    /// <inheritdoc />
    public string Id => "classic";

    /// <inheritdoc />
    public string Title => "Classic DPS";

    /// <inheritdoc />
    public IReadOnlyList<HarnessOperation> Operations { get; }

    private OperationParameter Project() => new(ProjectKey, "Project")
    {
        Default = "shy-classic",
        Help = "A project of its own (resource group, IoT Hub, DPS): a DPS linked to ADR cannot be used. A folder under " + Path.Combine(configRoot, "scenarios"),
    };

    private ScenarioContext Open(OperationContext c)
    {
        var folder = ScenarioSettings.Folder(configRoot, c[ProjectKey]);
        var settings = ScenarioSettings.Load(folder);
        if (!string.Equals(settings.SubscriptionId, c.SubscriptionId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"The project '{c[ProjectKey]}' belongs to another subscription: choose it, or save the project settings.");
        if (ClassicDps.Problems(settings) is { Count: > 0 } problems)
            throw new InvalidOperationException("Incomplete settings: " + string.Join("; ", problems));
        return new ScenarioContext(settings, folder, c.Arm.Rest, c.Tokens, c.Log);
    }

    private static string Outcome(ScenarioContext context, string done) =>
        context.Failures == 0 ? done : throw new InvalidOperationException($"{context.Failures} verification(s) failed, see the log.");

    private HarnessOperation Operation(string id, string title, string description, Func<ScenarioContext, CancellationToken, Task> run, string? confirmation = null) => new()
    {
        Id = id, Group = Group, Title = title, Description = description, Confirmation = confirmation,
        Parameters = [Project()],
        RunAsync = async (c, ct) =>
        {
            var context = Open(c);
            await run(context, ct);
            return Outcome(context, "Done.");
        },
    };

    private HarnessOperation Device() => new()
    {
        Id = "classic.device-create", Group = Group, Title = "3. Register a device",
        Description = "A new key and a certificate of the project's CA, registration through DPS and one message to the hub. The files stay in the project folder.",
        Parameters = [Project(), new(DeviceKey, "Device id")],
        RunAsync = async (c, ct) =>
        {
            var context = Open(c);
            var id = SafeDeviceId().IsMatch(c[DeviceKey]) ? c[DeviceKey] : throw new InvalidOperationException("A device id here has lowercase letters, digits, '.', '_' and '-', and starts with a letter or digit.");
            await ClassicDps.DeviceAsync(context, id, ct);
            return Outcome(context, $"'{id}' registered and connected.");
        },
    };

    // A DPS registration id is lowercase.
    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,127}$")]
    private static partial Regex SafeDeviceId();
}
