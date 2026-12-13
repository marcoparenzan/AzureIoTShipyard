using System.Buffers.Text;
using System.Text.Json.Nodes;
using AzureIoT.Rest;
using DotNetAzureHarness.RestCore.Auth;
using DotNetAzureHarness.Rest;

namespace Shipyard.Scenarios;

/// <summary>Creation (S0) and deletion (S100) of the Azure resources the other scenarios work on.</summary>
internal static class Infrastructure
{
    internal const string OwnerTag = "shipyardOwner";

    private static string Root(ScenarioSettings s) => $"{s.NamePrefix}-root-ca";

    // What S0 creates, and Event Grid for S11. A subscription that never used them refuses the creation.
    internal static readonly string[] Providers = ["Microsoft.Devices", "Microsoft.DeviceRegistry", "Microsoft.EventGrid"];

    internal static async Task RegisterProvidersAsync(ResourceGroups groups, Action<string> log, Func<TimeSpan, CancellationToken, Task> delay, CancellationToken ct)
    {
        foreach (var provider in Providers)
        {
            if (await groups.ProviderStateAsync(provider, ct) == "Registered")
                continue;
            log($"     registering {provider}, it can take some minutes");
            await groups.RegisterProviderAsync(provider, ct);
            for (var attempt = 0; await groups.ProviderStateAsync(provider, ct) != "Registered"; attempt++)
            {
                if (attempt == 60)
                    throw new TimeoutException($"{provider} is still not registered: run S0 again later.");
                await delay(TimeSpan.FromSeconds(10), ct);
            }
        }
    }

    public static async Task CreateAsync(ScenarioContext c, CancellationToken ct)
    {
        var s = c.Settings;
        await RegisterProvidersAsync(c.Groups, c.Log, Task.Delay, ct);
        var tags = new Dictionary<string, string> { [OwnerTag] = s.NamePrefix };
        var roles = new RoleAssignments(c.Arm, s.SubscriptionId);

        await c.Groups.EnsureAsync(s.ResourceGroup, s.Location, tags, ct);
        c.Log($"     resource group {s.ResourceGroup} is there");
        var ns = await c.Adr.EnsureNamespaceAsync(s.Location, ct, tags);
        c.Log($"     ADR namespace {s.AdrNamespace} is there");
        var dps = await c.Dps.EnsureAsync(s.DpsName, s.Location, tags: tags, ct: ct, systemIdentity: true);
        c.Log($"     DPS {s.DpsName} is there");
        var hub = await c.Hubs.EnsureAsync(s.HubName, s.Location, tags: tags, ct: ct, systemIdentity: true);
        c.Log($"     IoT Hub {s.HubName} is there");

        var namespaceId = ns["id"]!.GetValue<string>();
        var namespacePrincipal = Principal(ns, "ADR namespace");
        var dpsId = dps["id"]!.GetValue<string>();
        var hubId = hub["id"]!.GetValue<string>();
        var granted = 0;
        async Task Grant(string scope, string role, string principal, string type = "ServicePrincipal")
        {
            if (await roles.EnsureAsync(scope, role, principal, type, ct))
                granted++;
        }

        await Grant(dpsId, RoleAssignments.Contributor, namespacePrincipal);
        await Grant(namespaceId, RoleAssignments.Contributor, Principal(dps, "DPS"));
        await Grant(namespaceId, IotRoles.AdrAdministrator, namespacePrincipal);
        await Grant(hubId, RoleAssignments.Contributor, namespacePrincipal);
        await Grant(hubId, IotRoles.IotHubDataContributor, namespacePrincipal);
        await Grant(namespaceId, RoleAssignments.Contributor, Principal(hub, "IoT Hub"));

        // The data roles of whoever runs the scenarios: Owner is not enough for the data planes.
        var (caller, callerType) = await c.CallerAsync(ct);
        await Grant(dpsId, IotRoles.DpsDataContributor, caller, callerType);
        await Grant(hubId, IotRoles.IotHubDataContributor, caller, callerType);
        c.Log($"     role assignments: {granted} new");
        if (granted > 0)
        {
            c.Log("     waiting 90s for the roles to propagate");
            await Task.Delay(TimeSpan.FromSeconds(90), ct);
        }

        await c.Adr.LinkDpsAsync($"{s.NamePrefix}-dps", dpsId, ct);
        c.Log("     DPS linked to ADR");
        await c.Adr.LinkHubAsync($"{s.NamePrefix}-hub", hubId, ct);
        c.Log("     IoT Hub linked to ADR");

        await c.Adr.EnsureRootCaAsync(Root(s), s.Location, ct);
        await c.Adr.EnsureIssuingCaAsync(s.IssuingCa, s.Location, Root(s), ct);
        await c.Adr.EnsureCertificatePolicyAsync(s.IssuingCa, s.CertificatePolicy, s.Location, 30, ct);
        c.Verify($"CA hierarchy {Root(s)} / {s.IssuingCa} / {s.CertificatePolicy}", true);
    }

    /// <summary>Deletes hub, DPS and namespace, only when S0 tagged them as this project's. The resource group stays.</summary>
    public static async Task DeleteAsync(ScenarioContext c, CancellationToken ct)
    {
        var s = c.Settings;
        bool Owned(JsonNode? resource, string label)
        {
            if (resource is null)
            {
                c.Log($"     {label}: nothing to delete");
                return false;
            }

            if (resource["tags"]?[OwnerTag]?.GetValue<string>() == s.NamePrefix)
                return true;
            c.Log($"     {label}: kept, not created by this project (tag {OwnerTag} missing)");
            return false;
        }

        var eventGrid = s.EventGridName is { Length: > 0 } n ? n : s.AdrNamespace + "-eg";
        if (Owned(await c.EventGrid.GetAsync(eventGrid, ct), eventGrid))
            c.Log($"     {eventGrid}: {(await c.EventGrid.DeleteAsync(eventGrid, ct) ? "deleted" : "gone")}");
        if (Owned(await c.Hubs.GetAsync(s.HubName, ct), s.HubName))
            c.Log($"     {s.HubName}: {(await c.Hubs.DeleteAsync(s.HubName, ct) ? "deleted" : "gone")}");
        if (Owned(await c.Dps.GetAsync(s.DpsName, ct), s.DpsName))
            c.Log($"     {s.DpsName}: {(await c.Dps.DeleteAsync(s.DpsName, ct) ? "deleted" : "gone")}");
        if (!Owned(await c.Adr.GetNamespaceAsync(ct), s.AdrNamespace))
            return;

        var devices = new List<string>();
        await foreach (var device in c.Adr.ListDevicesAsync(ct))
            devices.Add(device["name"]!.GetValue<string>());
        foreach (var device in devices)
            await c.Adr.DeleteDeviceAsync(device, ct);
        await c.Adr.DeleteCertificatePolicyAsync(s.IssuingCa, s.CertificatePolicy, ct);
        await c.Adr.DeleteCertificateAuthorityAsync(s.IssuingCa, ct);
        await c.Adr.DeleteCertificateAuthorityAsync(Root(s), ct);
        c.Log($"     {s.AdrNamespace}: {(await c.Adr.DeleteNamespaceAsync(ct) ? "deleted" : "gone")} ({devices.Count} device(s) removed first)");
    }

    private static string Principal(JsonNode resource, string what) =>
        resource["identity"]?["principalId"]?.GetValue<string>()
        ?? throw new InvalidOperationException($"The {what} has no system-assigned identity: enable it and run S0 again.");

    /// <summary>Object id and kind of the signed-in identity, from the claims of its ARM token.</summary>
    public static (string ObjectId, string Type) ReadCaller(AccessToken token)
    {
        var parts = token.Token.Split('.');
        if (parts.Length != 3)
            throw new InvalidOperationException("The ARM token is not a JWT.");
        var claims = JsonNode.Parse(Base64Url.DecodeFromChars(parts[1]))!;
        return (claims["oid"]!.GetValue<string>(), claims["idtyp"]?.GetValue<string>() == "app" ? "ServicePrincipal" : "User");
    }
}
