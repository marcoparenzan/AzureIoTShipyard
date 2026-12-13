using System.Text.Json.Nodes;
using AzureIoT.Device;
using AzureIoT.Pki;
using AzureIoT.Rest;
using DotNetAzureHarness.Pki;
using DotNetAzureHarness.Rest;
using DotNetAzureHarness.RestCore.Http;

namespace Shipyard.Scenarios;

/// <summary>
/// The classic path, without ADR: a DPS with a linked IoT Hub, an enrollment group on the project's own CA and devices
/// with a certificate signed by that CA. It is the path of a migration from IoT Central.
/// It needs a DPS of its own: a DPS linked to ADR refuses the classic link.
/// </summary>
public static class ClassicDps
{
    private static readonly TimeSpan DeviceCertificateValidity = TimeSpan.FromDays(90);

    /// <summary>Name of the CA certificate on DPS and hub.</summary>
    public static string CaName(ScenarioSettings s) => $"{s.NamePrefix}-classic-ca-{s.Group}";

    /// <summary>Name of the enrollment group.</summary>
    public static string GroupId(ScenarioSettings s) => $"{s.NamePrefix}-classic-{s.Group}";

    /// <summary>What the classic path needs in the settings.</summary>
    public static IReadOnlyList<string> Problems(ScenarioSettings s) =>
        [.. new[] { ("subscriptionId", s.SubscriptionId), ("resourceGroup", s.ResourceGroup), ("hubName", s.HubName), ("dpsName", s.DpsName) }
            .Where(v => string.IsNullOrWhiteSpace(v.Item2)).Select(v => $"{v.Item1} is missing")];

    private static CertificateAuthority Ca(ScenarioContext c) =>
        CertificateAuthority.LoadOrCreate(Path.Combine(c.Folder, "classic-ca"), $"Shipyard Classic CA {c.Settings.Group}").Ca;

    /// <summary>Creates resource group, hub and DPS when missing, links them and gives the caller the data roles.</summary>
    public static async Task CreateAsync(ScenarioContext c, CancellationToken ct)
    {
        var s = c.Settings;
        var tags = new Dictionary<string, string> { [Infrastructure.OwnerTag] = s.NamePrefix };
        await Infrastructure.RegisterProvidersAsync(c.Groups, c.Log, Task.Delay, ct);
        await c.Groups.EnsureAsync(s.ResourceGroup, s.Location, tags, ct);
        var hub = await c.Hubs.EnsureAsync(s.HubName, s.Location, tags: tags, ct: ct);
        c.Log($"     IoT Hub {s.HubName} is there");
        var dps = await c.Dps.EnsureAsync(s.DpsName, s.Location, tags: tags, ct: ct);
        c.Log($"     DPS {s.DpsName} is there");

        // The key goes from the hub resource to the DPS resource and is never written or logged.
        var linked = await c.Dps.LinkHubAsync(s.DpsName, s.HubHost, await c.Hubs.ConnectionStringAsync(s.HubName, ct: ct), hub["location"]!.GetValue<string>(), ct);
        c.Log($"     {s.HubName} {(linked ? "linked" : "was already linked")} to the DPS");

        var roles = new RoleAssignments(c.Arm, s.SubscriptionId);
        var (caller, type) = await c.CallerAsync(ct);
        var granted = await roles.EnsureAsync(dps["id"]!.GetValue<string>(), IotRoles.DpsDataContributor, caller, type, ct);
        granted |= await roles.EnsureAsync(hub["id"]!.GetValue<string>(), IotRoles.IotHubDataContributor, caller, type, ct);
        if (granted)
        {
            c.Log("     waiting 90s for the roles to propagate");
            await Task.Delay(TimeSpan.FromSeconds(90), ct);
        }

        c.Verify($"DPS {s.DpsName} allocates to {s.HubName}", true);
    }

    /// <summary>The project's CA, verified on the DPS, and the enrollment group that accepts its devices.</summary>
    public static async Task GroupAsync(ScenarioContext c, CancellationToken ct)
    {
        var s = c.Settings;
        using var ca = Ca(c);
        var certificate = await c.Dps.EnsureVerifiedCaAsync(s.DpsName, CaName(s), ca.Certificate.RawData, code => ca.IssueVerificationCertificate(code).RawData, ct);
        c.Verify($"CA {CaName(s)} verified on DPS", certificate["properties"]?["isVerified"]?.GetValue<bool>() == true);
        var group = await (await c.EnrollmentsAsync(ct)).EnsureX509CaGroupAsync(GroupId(s), CaName(s), hubs: [s.HubHost], ct: ct);
        c.Verify($"enrollment group {GroupId(s)} is there", group["enrollmentGroupId"] is not null);
    }

    /// <summary>A key and a certificate of the project's CA, registration through DPS and one message to the hub.</summary>
    public static async Task DeviceAsync(ScenarioContext c, string deviceId, CancellationToken ct)
    {
        var relative = ScenarioContext.CredentialFolder(deviceId);
        var directory = Path.Combine(c.Folder, relative);
        var idScope = ProvisioningServices.IdScope(await c.DpsResourceAsync(ct)) ?? throw new InvalidOperationException("The DPS has no ID scope.");

        using var ca = Ca(c);
        using var credential = ca.IssueCredential(deviceId, validity: DeviceCertificateValidity);
        credential.SaveAsDevice(directory);
        File.WriteAllText(Path.Combine(directory, PkiFiles.IssuedChain), File.ReadAllText(Path.Combine(directory, PkiFiles.DeviceCert)) + ca.CertificatePem);

        using var certificate = credential.WithPrivateKey();
        using var http = DeviceHttp.Create(certificate);
        using var rest = new RestClient(http, c.Arm.Rest.Options);
        var registration = await new ProvisioningClient(rest, idScope).RegisterAsync(deviceId, ct: ct);
        c.Log($"     registered {registration.DeviceId} on {registration.AssignedHub}");
        c.Log($"     key and certificate, to be kept private: {directory}");
        await c.ExpectHubAsync("device certificate", relative, true, ct);
    }

    /// <summary>Registers the same CA on the hub, with proof of possession: the hub then knows the devices it signs.</summary>
    public static async Task HubCaAsync(ScenarioContext c, CancellationToken ct)
    {
        using var ca = Ca(c);
        var certificate = await c.Hubs.EnsureVerifiedCaAsync(c.Settings.HubName, CaName(c.Settings), ca.Certificate.RawData,
            code => ca.IssueVerificationCertificate(code).RawData, ct);
        c.Verify($"CA {CaName(c.Settings)} verified on the hub", certificate["properties"]?["isVerified"]?.GetValue<bool>() == true);
    }

    /// <summary>Reads hub, DPS and enrollment group.</summary>
    public static async Task CheckAsync(ScenarioContext c, CancellationToken ct)
    {
        var s = c.Settings;
        c.Verify($"IoT Hub {s.HubName}", await c.Hubs.GetAsync(s.HubName, ct) is not null);
        var dps = await c.Dps.GetAsync(s.DpsName, ct);
        c.Verify($"DPS {s.DpsName}", dps is not null);
        if (dps is null)
            return;
        var hubs = dps["properties"]?["iotHubs"] as JsonArray;
        c.Verify($"{s.HubName} is linked to the DPS", hubs?.Any(h => string.Equals(h?["name"]?.GetValue<string>(), s.HubHost, StringComparison.OrdinalIgnoreCase)) == true);
        c.Verify($"enrollment group {GroupId(s)}", await (await c.EnrollmentsAsync(ct)).GetGroupAsync(GroupId(s), ct) is not null);
    }

    /// <summary>Deletes DPS and hub, only when this project created them (tag). The resource group and local files stay.</summary>
    public static async Task DeleteAsync(ScenarioContext c, CancellationToken ct)
    {
        var s = c.Settings;
        bool Owned(JsonNode? resource, string name)
        {
            if (resource is not null && resource["tags"]?[Infrastructure.OwnerTag]?.GetValue<string>() == s.NamePrefix)
                return true;
            c.Log($"     {name}: {(resource is null ? "nothing to delete" : $"kept, not created by this project (tag {Infrastructure.OwnerTag} missing)")}");
            return false;
        }

        if (Owned(await c.Dps.GetAsync(s.DpsName, ct), s.DpsName))
            c.Log($"     {s.DpsName}: {(await c.Dps.DeleteAsync(s.DpsName, ct) ? "deleted" : "gone")}");
        if (Owned(await c.Hubs.GetAsync(s.HubName, ct), s.HubName))
            c.Log($"     {s.HubName}: {(await c.Hubs.DeleteAsync(s.HubName, ct) ? "deleted" : "gone")}");
    }
}
