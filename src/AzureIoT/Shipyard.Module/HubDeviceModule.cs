using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AzureIoT.Pki;
using AzureIoT.Rest;
using DotNetAzureHarness.Operations;
using DotNetAzureHarness.Pki;
using DotNetAzureHarness.Rest;
using Shipyard.Scenarios;

namespace Shipyard.Module;

/// <summary>
/// The device identities of the IoT Hub of a project: any device, not only the one of the scenarios. Credentials of the
/// devices created here are kept in the project folder, outside the repositories.
/// </summary>
public sealed partial class HubDeviceModule : IHarnessModule
{
    private const string Group = "IoT Hub devices";
    private const string ProjectKey = "iot.project";
    private const string DeviceKey = "hub.device";
    private const string CredentialKey = "hub.credential";
    private const string Thumbprint = "Self-signed certificate (thumbprint)";
    private const string Adr = "DPS with an ADR certificate";

    private readonly string configRoot;

    /// <summary>The module on <see cref="IotModule.DefaultConfigRoot"/>.</summary>
    public HubDeviceModule() : this(IotModule.DefaultConfigRoot)
    {
    }

    /// <summary>The module on another configuration root.</summary>
    public HubDeviceModule(string configRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configRoot);
        this.configRoot = configRoot;
        Operations = [Access(), List(), Create(), Show(), SetEnabled(true), SetEnabled(false), Delete()];
    }

    /// <inheritdoc />
    public string Id => "hub";

    /// <inheritdoc />
    public string Title => "IoT Hub devices";

    /// <inheritdoc />
    public IReadOnlyList<HarnessOperation> Operations { get; }

    private OperationParameter Project() => new(ProjectKey, "Project")
    {
        Default = "shy-infra",
        Help = "Its settings name the IoT Hub. A folder under " + Path.Combine(configRoot, "scenarios"),
        Suggest = (_, _) =>
        {
            var root = Path.Combine(configRoot, "scenarios");
            IReadOnlyList<string> names = Directory.Exists(root)
                ? [.. Directory.EnumerateDirectories(root).Where(d => File.Exists(Path.Combine(d, "settings.json"))).Select(d => Path.GetFileName(d)).Order(StringComparer.OrdinalIgnoreCase)]
                : [];
            return Task.FromResult(names);
        },
    };

    private OperationParameter Device() => new(DeviceKey, "Device id")
    {
        Suggest = async (c, ct) => [.. (await Open(c).HubDevices.ListAsync(100, ct)).Select(d => d["deviceId"]!.GetValue<string>()).Order(StringComparer.OrdinalIgnoreCase)],
        SuggestDependsOn = [ProjectKey],
    };

    private ScenarioContext Open(OperationContext c)
    {
        var folder = ScenarioSettings.Folder(configRoot, c[ProjectKey]);
        var settings = ScenarioSettings.Load(folder);
        if (!string.Equals(settings.SubscriptionId, c.SubscriptionId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"The project '{c[ProjectKey]}' belongs to another subscription: choose it, or save the project settings.");
        if (string.IsNullOrWhiteSpace(settings.HubName))
            throw new InvalidOperationException("The project has no IoT Hub: save the project settings.");
        return new ScenarioContext(settings, folder, c.Arm.Rest, c.Tokens, c.Log);
    }

    private static string DeviceId(OperationContext c) =>
        SafeDeviceId().IsMatch(c[DeviceKey]) ? c[DeviceKey] : throw new InvalidOperationException("A device id here has letters, digits, '.', '_' and '-', and starts with a letter or digit.");

    private HarnessOperation Access() => new()
    {
        Id = "hub.access", Group = Group, Title = "Give myself access to the devices",
        Description = "Assigns IoT Hub Data Contributor on the hub to the signed-in identity: being Owner is not enough. It takes a few minutes to apply.",
        Parameters = [Project()],
        RunAsync = async (c, ct) =>
        {
            var context = Open(c);
            var hub = await context.Hubs.GetAsync(context.Settings.HubName, ct) ?? throw new InvalidOperationException($"IoT Hub '{context.Settings.HubName}' not found.");
            var (caller, type) = await context.CallerAsync(ct);
            var added = await new RoleAssignments(c.Arm, context.Settings.SubscriptionId).EnsureAsync(hub["id"]!.GetValue<string>(), IotRoles.IotHubDataContributor, caller, type, ct);
            return added ? "Role assigned: wait a few minutes before using the devices." : "The role was already assigned.";
        },
    };

    private HarnessOperation List() => new()
    {
        Id = "hub.device-list", Group = Group, Title = "List devices",
        Description = "The device identities of the hub.",
        Parameters = [Project()],
        RunAsync = async (c, ct) =>
        {
            var devices = await Open(c).HubDevices.ListAsync(ct: ct);
            foreach (var d in devices.OrderBy(d => d["deviceId"]!.GetValue<string>(), StringComparer.OrdinalIgnoreCase))
                c.Log($"{d["deviceId"],-40} {d["status"],-9} {d["authenticationType"],-22} {d["connectionState"]}");
            return $"{devices.Count} device(s).";
        },
    };

    private HarnessOperation Create() => new()
    {
        Id = "hub.device-create", Group = Group, Title = "Create a device and its credential",
        Description = "With a self-signed certificate the hub keeps its thumbprint. Through DPS the device registers with the fleet's bootstrap certificate and receives an ADR certificate (run S2 and S3 first). Key and certificates are saved in the project folder.",
        Parameters =
        [
            Project(), new(DeviceKey, "Device id"),
            new(CredentialKey, "Credential") { Kind = ParameterKind.Choice, Choices = [Thumbprint, Adr], Default = Thumbprint },
        ],
        RunAsync = async (c, ct) =>
        {
            var context = Open(c);
            var id = DeviceId(c);
            if (await context.HubDevices.GetAsync(id, ct) is not null)
                throw new InvalidOperationException($"'{id}' already exists on the hub.");

            string folder;
            if (c[CredentialKey] == Adr)
            {
                if (context.Settings.Problems() is { Count: > 0 } problems)
                    throw new InvalidOperationException("Incomplete settings: " + string.Join("; ", problems));
                folder = await context.RegisterAsync(id, ct);
            }
            else
            {
                folder = ScenarioContext.CredentialFolder(id);
                using var credential = ClientCredential.CreateSelfSigned(id);
                credential.SaveAsDevice(Path.Combine(context.Folder, folder));
                await context.HubDevices.CreateThumbprintAsync(id, credential.Certificate.Thumbprint, ct);
                c.Log($"thumbprint {credential.Certificate.Thumbprint}, expires {credential.Certificate.NotAfter:yyyy-MM-dd}");
            }

            return $"'{id}' created. Key and certificate, to be kept private: {Path.Combine(context.Folder, folder)}";
        },
    };

    private HarnessOperation Show() => new()
    {
        Id = "hub.device-show", Group = Group, Title = "Show a device",
        Description = "State and authentication of one device. Keys are not shown.",
        Parameters = [Project(), Device()],
        RunAsync = async (c, ct) =>
        {
            var id = DeviceId(c);
            var device = await Open(c).HubDevices.GetAsync(id, ct) ?? throw new InvalidOperationException($"'{id}' is not on the hub.");
            foreach (var field in new[] { "deviceId", "status", "connectionState", "lastActivityTime" })
                c.Log($"{field,-20} {device[field]}");
            c.Log($"{"authentication",-20} {device["authentication"]?["type"]}");
            if (device["authentication"]?["x509Thumbprint"]?["primaryThumbprint"] is JsonValue thumbprint)
                c.Log($"{"thumbprint",-20} {thumbprint}");
            return $"'{id}' is {device["status"]}.";
        },
    };

    private HarnessOperation SetEnabled(bool enabled) => new()
    {
        Id = enabled ? "hub.device-enable" : "hub.device-disable", Group = Group, Title = enabled ? "Enable a device" : "Disable a device",
        Description = enabled ? "Lets the device connect again. Its credential does not change." : "The hub refuses the device until it is enabled again. The identity and its credential stay.",
        Parameters = [Project(), Device()],
        RunAsync = async (c, ct) =>
        {
            var id = DeviceId(c);
            return await Open(c).HubDevices.SetEnabledAsync(id, enabled, ct)
                ? $"'{id}' is {(enabled ? "enabled" : "disabled")}."
                : throw new InvalidOperationException($"'{id}' is not on the hub.");
        },
    };

    private HarnessOperation Delete() => new()
    {
        Id = "hub.device-delete", Group = Group, Title = "Delete a device",
        Description = "Deletes the identity on the hub. Local files, ADR device and DPS registration stay.",
        Confirmation = "The device identity is deleted and the device can no longer connect.",
        Parameters = [Project(), Device()],
        RunAsync = async (c, ct) =>
        {
            var id = DeviceId(c);
            return await Open(c).HubDevices.DeleteAsync(id, ct) ? $"'{id}' deleted." : $"'{id}' was not on the hub.";
        },
    };

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$")]
    private static partial Regex SafeDeviceId();
}
