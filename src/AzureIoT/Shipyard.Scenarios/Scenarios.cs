using AzureIoT.Device;
using AzureIoT.Rest;

namespace Shipyard.Scenarios;

/// <summary>A named, rerunnable scenario.</summary>
/// <param name="Id">Identifier, as in the plan (<c>S4</c>).</param>
/// <param name="Title">One line.</param>
/// <param name="Steps">What it does, for <c>scenario show</c>.</param>
/// <param name="RunAsync">The work.</param>
public sealed record Scenario(string Id, string Title, IReadOnlyList<string> Steps, Func<ScenarioContext, CancellationToken, Task> RunAsync);

/// <summary>The scenario catalogue.</summary>
public static class ScenarioCatalog
{
    /// <summary>All scenarios, in running order.</summary>
    public static IReadOnlyList<Scenario> All { get; } =
    [
        new("S0", "Create the infrastructure", ["resource providers registered", "resource group, ADR namespace, DPS, IoT Hub with identities", "roles, ADR links, root and issuing CA, certificate policy", "existing resources are kept"], Infrastructure.CreateAsync),
        new("S1", "Check the infrastructure", ["read resource group, hub, DPS and ADR namespace", "nothing is created"], CheckAsync),
        new("S2", "Bootstrap CA of the fleet, uploaded and verified on DPS", ["create the CA once, keys in the project folder", "upload it and prove possession"], CaAsync),
        new("S3", "Enrollment group with ADR issuance", ["group on the fleet CA", "ADR issuing CA and policy, static allocation to the hub"], GroupAsync),
        new("S4", "First registration and verification", ["register with a CSR", "the hub accepts the certificate"], RegisterAsync),
        new("S5", "Credentials inventory", ["CA, DPS record, hub identity, ADR device and profiles, local certificates"], DeviceScenarios.InventoryAsync),
        new("S6", "Renewal and verification", ["register again with a new key", "new certificate accepted, old one still accepted"], RenewAsync),
        new("S7", "Revocation and verification", ["revoke the device certificates in ADR", "current and previous refused"], RevokeAsync),
        new("S8", "New registration after revocation", ["register again", "new accepted, revoked still refused"], ReRegisterAsync),
        new("S9", "Disable and re-enable", ["disable in ADR: a valid certificate is refused", "registration fails while disabled", "re-enable and register again"], DisableAsync),
        new("S10", "Autonomous ADR devices", ["create devices without credentials", "update, disable, query group", "delete them"], DeviceScenarios.AutonomousAsync),
        new("S11", "MQTT broker with an ADR certificate", ["Event Grid namespace with MQTT", "client registered by thumbprint", "accepted; another certificate refused"], DeviceScenarios.MqttAsync),
        new("S12", "Your own service trusts the ADR certificate", ["local TLS service that trusts only the ADR Root", "current certificate recognised, bootstrap refused", "revoked one checked against the CRL"], DeviceScenarios.OwnServiceAsync),
        new("S14", "Signed file", ["server signs, device verifies", "a modified file is refused; local only"], DeviceScenarios.SignedPayloadAsync),
        new("S15", "Telemetry into Fabric", ["Eventhouse, table and Eventstream in the Fabric workspace", "hub route to the Eventstream, no manual step", "a device message is found in the table"], FabricScenarios.RunAsync),
        new("S98", "Remove the Fabric pipeline", ["delete the hub route", "delete Eventstream and Eventhouse with its data"], FabricScenarios.RemoveAsync),
        new("S99", "Teardown", ["delete hub identity, ADR device, DPS registration, group and CA", "key files stay in the project folder"], TeardownAsync),
        new("S100", "Delete the infrastructure", ["delete hub, DPS and ADR namespace created by S0 (recognised by tag)", "the resource group stays"], Infrastructure.DeleteAsync),
    ];

    /// <summary>Finds a scenario by id, ignoring case.</summary>
    public static Scenario Find(string id) =>
        All.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException($"Unknown scenario '{id}'. Known: {string.Join(", ", All.Select(s => s.Id))}.");

    private static async Task CheckAsync(ScenarioContext c, CancellationToken ct)
    {
        var s = c.Settings;
        c.Verify($"resource group {s.ResourceGroup}", await c.Groups.GetAsync(s.ResourceGroup, ct) is not null);
        c.Verify($"IoT Hub {s.HubName}", await c.Hubs.GetAsync(s.HubName, ct) is not null);
        c.Verify($"DPS {s.DpsName}", await c.Dps.GetAsync(s.DpsName, ct) is not null);
        c.Verify($"ADR namespace {s.AdrNamespace}", await c.Adr.GetNamespaceAsync(ct) is not null);
    }

    private static async Task CaAsync(ScenarioContext c, CancellationToken ct)
    {
        using var ca = c.BootstrapCa();
        var result = await c.Dps.EnsureVerifiedCaAsync(c.Settings.DpsName, c.Settings.CaName, ca.Certificate.RawData,
            code => ca.IssueVerificationCertificate(code).RawData, ct);
        c.Verify($"CA {c.Settings.CaName} verified on DPS", result["properties"]?["isVerified"]?.GetValue<bool>() == true);
    }

    private static async Task GroupAsync(ScenarioContext c, CancellationToken ct)
    {
        var s = c.Settings;
        var group = await (await c.EnrollmentsAsync(ct)).EnsureX509CaGroupAsync(s.GroupId, s.CaName,
            new AdrIssuer(s.AdrNamespace, s.IssuingCa, s.CertificatePolicy), [s.HubHost], ct);
        c.Verify($"group {s.GroupId} issues from {s.IssuingCa}", group["certificateAuthorityName"]?.GetValue<string>() == s.IssuingCa);
    }

    private static async Task RegisterAsync(ScenarioContext c, CancellationToken ct)
    {
        await c.RegisterDeviceAsync(ct);
        await c.ExpectHubAsync("operational certificate", c.State.Current!, true, ct);
    }

    private static async Task RenewAsync(ScenarioContext c, CancellationToken ct)
    {
        ScenarioContext.Require(c.State.Current, "S4");
        await c.RegisterDeviceAsync(ct);
        await c.ExpectHubAsync("new certificate", c.State.Current!, true, ct);
        await c.ExpectHubAsync("previous certificate", c.State.Previous!, true, ct, 20);
    }

    private static async Task RevokeAsync(ScenarioContext c, CancellationToken ct)
    {
        var current = ScenarioContext.Require(c.State.Current, "S4");
        var device = await c.AdrDeviceNameAsync(ct);
        var profiles = 0;
        await foreach (var profile in c.Adr.ListAuthenticationProfilesAsync(device, ct))
        {
            if (profile["properties"]?["authenticationType"]?.GetValue<string>() != "CertificateAuthoritySignedX509Certificate")
                continue;
            await c.Adr.RevokeCertificatesAsync(device, profile["name"]!.GetValue<string>(), ct);
            profiles++;
        }

        c.Verify($"certificates revoked on {profiles} profile(s)", profiles > 0);
        c.State.Revoked = current;
        c.State.Save(c.Folder);
        await c.ExpectHubAsync("current certificate", current, false, ct);
        if (c.State.Previous is { } previous)
            await c.ExpectHubAsync("previous certificate", previous, false, ct, 30);
    }

    private static async Task ReRegisterAsync(ScenarioContext c, CancellationToken ct)
    {
        var revoked = ScenarioContext.Require(c.State.Revoked, "S7");
        await c.RegisterDeviceAsync(ct);
        await c.ExpectHubAsync("new certificate", c.State.Current!, true, ct);
        await c.ExpectHubAsync("revoked certificate", revoked, false, ct, 20);
    }

    private static async Task DisableAsync(ScenarioContext c, CancellationToken ct)
    {
        var current = ScenarioContext.Require(c.State.Current, "S4");
        var device = await c.AdrDeviceNameAsync(ct);
        try
        {
            await c.Adr.SetEnabledAsync(device, false, ct);
            await c.ExpectHubAsync("valid certificate of a disabled device", current, false, ct);
            var refused = false;
            try
            {
                await c.RegisterDeviceAsync(ct);
            }
            catch (RegistrationFailedException e)
            {
                refused = true;
                c.Log($"     DPS error code: {e.ErrorCode}");
            }

            c.Verify("registration refused while disabled", refused);
        }
        finally
        {
            // Never leave the device disabled, also when a check fails or the run is cancelled.
            await c.Adr.SetEnabledAsync(device, true, CancellationToken.None);
            c.Log("     device enabled again");
        }

        await c.RegisterDeviceAsync(ct);
        await c.ExpectHubAsync("certificate from a new registration", c.State.Current!, true, ct);
    }

    private static async Task TeardownAsync(ScenarioContext c, CancellationToken ct)
    {
        var s = c.Settings;
        c.Log($"     hub identity: {Removed(await c.HubDevices.DeleteAsync(s.DeviceId, ct))}");
        var device = (await c.Adr.FindByExternalIdAsync(s.DeviceId, ct))?["name"]?.GetValue<string>();
        c.Log($"     ADR device: {Removed(device is not null && await c.Adr.DeleteDeviceAsync(device, ct))}");
        var enrollments = await c.EnrollmentsAsync(ct);
        c.Log($"     DPS registration: {Removed(await enrollments.DeleteRegistrationAsync(s.DeviceId, ct))}");
        c.Log($"     enrollment group: {Removed(await enrollments.DeleteGroupAsync(s.GroupId, ct))}");
        c.Log($"     CA certificate: {Removed(await c.Dps.DeleteCertificateAsync(s.DpsName, s.CaName, ct))}");
        c.State.Current = c.State.Previous = c.State.Revoked = null;
        c.State.Save(c.Folder);

        static string Removed(bool removed) => removed ? "deleted" : "nothing to delete";
    }
}
