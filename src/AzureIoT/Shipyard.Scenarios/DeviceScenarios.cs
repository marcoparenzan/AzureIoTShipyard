using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using AzureIoT.Device;
using AzureIoT.Pki;
using DotNetAzureHarness.Pki.Payload;
using AzureIoT.Rest;
using DotNetAzureHarness.Pki;

namespace Shipyard.Scenarios;

/// <summary>Inventory (S5), autonomous devices (S10), MQTT broker (S11) and signed files (S14).</summary>
internal static class DeviceScenarios
{
    public static async Task InventoryAsync(ScenarioContext c, CancellationToken ct)
    {
        var s = c.Settings;
        using (var ca = c.BootstrapCa())
            c.Log($"     bootstrap CA   {ca.Certificate.Subject}, expires {ca.Certificate.NotAfter:yyyy-MM-dd}");

        var onDps = await c.Dps.GetCertificateAsync(s.DpsName, s.CaName, ct);
        c.Log($"     DPS CA         {(onDps is null ? "absent" : $"{s.CaName}, verified {onDps["properties"]?["isVerified"]}")}");
        var enrollments = await c.EnrollmentsAsync(ct);
        var registration = await enrollments.GetRegistrationAsync(s.DeviceId, ct);
        c.Log($"     DPS record     {(registration is null ? "absent" : $"{registration["status"]} on {registration["assignedHub"]}")}");
        var identity = await c.HubDevices.GetAsync(s.DeviceId, ct);
        c.Log($"     hub identity   {(identity is null ? "absent" : $"{identity["status"]}, {identity["authentication"]?["type"]}")}");

        var device = await c.Adr.FindByExternalIdAsync(s.DeviceId, ct);
        if (device is null)
            c.Log("     ADR device     absent");
        else
        {
            var name = device["name"]!.GetValue<string>();
            c.Log($"     ADR device     {name}, {device["properties"]?["enablementState"]}");
            await foreach (var profile in c.Adr.ListAuthenticationProfilesAsync(name, ct))
                c.Log($"     ADR profile    {profile["name"]}: {profile["properties"]?["authenticationType"]}");
        }

        foreach (var (label, folder) in new[] { ("current", c.State.Current), ("previous", c.State.Previous), ("revoked", c.State.Revoked) })
        {
            if (folder is null)
                continue;
            var summary = CertificateSummary.OfFirstIn(File.ReadAllText(Path.Combine(c.Folder, folder, PkiFiles.IssuedChain)));
            c.Log($"     local {label,-8} {summary.Sha1Thumbprint[..12]}…, {summary.DaysLeft} days left");
        }

        c.Verify("inventory read", true);
    }

    public static async Task AutonomousAsync(ScenarioContext c, CancellationToken ct)
    {
        var s = c.Settings;
        string[] names = [$"{s.NamePrefix}-auto-01", $"{s.NamePrefix}-auto-02"];
        var group = $"{s.NamePrefix}-group-autonomous";
        var model = $"{s.NamePrefix}-SensorV1";
        try
        {
            foreach (var name in names)
            {
                await c.Adr.CreateDeviceAsync(name, s.Location, properties: new JsonObject
                {
                    ["externalDeviceId"] = "factory-" + name,
                    ["manufacturer"] = "Contoso",
                    ["model"] = model,
                    ["softwareRevision"] = "1.0.0",
                }, ct: ct);
                c.Log($"     {name} created, without credentials");
            }

            var profiles = 0;
            await foreach (var _ in c.Adr.ListAuthenticationProfilesAsync(names[0], ct))
                profiles++;
            c.Log($"     authentication profiles of {names[0]}: {profiles}");

            await c.Adr.UpdateDeviceAsync(names[0], new JsonObject { ["softwareRevision"] = "1.1.0" }, ct);
            await c.Adr.SetEnabledAsync(names[1], false, ct);
            var first = await c.Adr.GetDeviceAsync(names[0], ct);
            var second = await c.Adr.GetDeviceAsync(names[1], ct);
            c.Verify("software revision updated", first?["properties"]?["softwareRevision"]?.GetValue<string>() == "1.1.0");
            c.Verify("second device disabled", second?["properties"]?["enablementState"]?.GetValue<string>() == "Disabled");

            await c.Adr.EnsureGroupAsync(group, $"WHERE model = '{model}'", s.Location, ct);
            IReadOnlyList<JsonNode> members = [];
            for (var attempt = 0; attempt < 18 && members.Count < names.Length; attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                members = await c.Adr.ListGroupMembersAsync(group, ct);
            }

            c.Verify($"group {group} has both devices ({members.Count} member(s))", members.Count == names.Length);
        }
        finally
        {
            // These are test objects: remove them also when a step fails.
            await c.Adr.DeleteGroupAsync(group, CancellationToken.None);
            foreach (var name in names)
                await c.Adr.DeleteDeviceAsync(name, CancellationToken.None);
            c.Log("     group and devices deleted");
        }
    }

    public static async Task MqttAsync(ScenarioContext c, CancellationToken ct)
    {
        var s = c.Settings;
        var directory = Path.Combine(c.Folder, ScenarioContext.Require(c.State.Current, "S4"));
        var name = s.EventGridName is { Length: > 0 } n ? n : s.AdrNamespace + "-eg";
        var ns = await c.EventGrid.EnsureMqttNamespaceAsync(name, s.Location, new Dictionary<string, string> { [Infrastructure.OwnerTag] = s.NamePrefix }, ct);
        var host = AzureIoT.Rest.EventGrid.MqttHostName(ns) ?? throw new InvalidOperationException("The namespace has no MQTT host name.");
        c.Log($"     MQTT broker {host}");

        var key = EcKeys.ImportPem(File.ReadAllText(Path.Combine(directory, PkiFiles.DeviceKey)));
        using var issued = new ClientCredential(key, Pem.ReadCertificates(File.ReadAllText(Path.Combine(directory, PkiFiles.IssuedChain)))[0]);
        await c.EventGrid.SetThumbprintClientAsync(name, s.DeviceId, issued.Certificate.Thumbprint, ct);
        c.Log($"     client {s.DeviceId} registered with the thumbprint of the current certificate");

        using var certificate = issued.WithPrivateKey();
        // A new broker or client takes a while: until then it refuses, or just closes the connection.
        (int? Code, string? Failure) answer = default;
        for (var attempt = 0; attempt < 24 && answer.Code != 0; attempt++)
        {
            if (attempt > 0)
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            answer = await MqttProbe.TryConnectAsync(host, s.DeviceId, s.DeviceId, certificate, ct: ct);
        }

        c.Verify($"broker accepts the ADR certificate ({answer.Failure ?? $"CONNACK {answer.Code}"})", answer.Code == 0);

        using var stranger = ClientCredential.CreateSelfSigned(s.DeviceId);
        using var strangerCertificate = stranger.WithPrivateKey();
        var refused = await MqttProbe.TryConnectAsync(host, s.DeviceId, s.DeviceId, strangerCertificate, ct: ct);
        c.Verify($"broker refuses another certificate with the same name ({refused.Failure ?? $"CONNACK {refused.Code}"})", refused.Code != 0);
    }

    public static async Task OwnServiceAsync(ScenarioContext c, CancellationToken ct)
    {
        var directory = Path.Combine(c.Folder, ScenarioContext.Require(c.State.Current, "S4"));
        var chain = Pem.ReadCertificates(File.ReadAllText(Path.Combine(directory, PkiFiles.IssuedChain)));
        if (chain.Count < 3)
            throw new InvalidOperationException("The issued chain has no ADR Root: register the device again.");
        X509Certificate2[] anchors = [chain[^1]];
        var intermediates = chain.Skip(1).Take(chain.Count - 2).ToArray();
        var options = ChainValidationOptions.AdrDevice with { CheckRevocationOnline = true };

        async Task<(string? Name, string Reason)> Call(string folder, string certificateFile, string keyFile)
        {
            var leaf = Pem.ReadCertificates(File.ReadAllText(Path.Combine(folder, certificateFile)))[0];
            using var credential = new ClientCredential(EcKeys.ImportPem(File.ReadAllText(Path.Combine(folder, keyFile))), leaf);
            using var certificate = credential.WithPrivateKey();
            return await CertificateGate.TryAsync(certificate, anchors, intermediates, options, ct);
        }

        var current = await Call(directory, PkiFiles.IssuedChain, PkiFiles.DeviceKey);
        c.Verify($"own service recognises the ADR certificate as {current.Name ?? "(refused: " + current.Reason + ")"}", current.Name == c.Settings.DeviceId);
        var bootstrap = await Call(directory, PkiFiles.BootstrapCert, PkiFiles.BootstrapKey);
        c.Verify($"own service refuses the bootstrap certificate of the same device ({bootstrap.Reason})", bootstrap.Name is null);

        if (c.State.Revoked is { } revoked)
        {
            // Revocation reaches a service through the CRL that ADR publishes; its timing is not under our control.
            var old = await Call(Path.Combine(c.Folder, revoked), PkiFiles.IssuedChain, PkiFiles.DeviceKey);
            c.Log($"     revoked certificate: {(old.Name is null ? "refused (" + old.Reason + ")" : "still accepted: the CRL does not list it yet")}");
        }
    }

    public static Task SignedPayloadAsync(ScenarioContext c, CancellationToken ct)
    {
        var folder = Directory.CreateDirectory(Path.Combine(c.Folder, "signed-payload")).FullName;
        var keyFile = Path.Combine(folder, "server-signing-key.pem");
        using var server = File.Exists(keyFile) ? EcKeys.ImportPem(File.ReadAllText(keyFile)) : ECDsa.Create(ECCurve.NamedCurves.nistP384);
        if (!File.Exists(keyFile))
            File.WriteAllText(keyFile, EcKeys.ExportPrivateKeyPem(server));
        using var devicePublicKey = ECDsa.Create(server.ExportParameters(false));

        var store = new PayloadStore(Path.Combine(folder, "device"), ".json");
        var good = SignedPayload.Utf8("{ \"telemetryIntervalSeconds\": 30 }");
        var installed = store.Install(good, SignedPayload.Sign(good, "1.0.0", server), devicePublicKey, _ => true);
        c.Verify($"the device installs the signed file: {installed.Outcome}", installed.Outcome == InstallOutcome.Activated);

        var tampered = SignedPayload.Utf8("{ \"telemetryIntervalSeconds\": 1 }");
        var rejected = store.Install(tampered, SignedPayload.Sign(good, "1.1.0", server), devicePublicKey, _ => true);
        c.Verify($"a modified file is refused: {rejected.Check}", rejected.Outcome == InstallOutcome.Rejected);

        var broken = store.Install(tampered, SignedPayload.Sign(tampered, "1.2.0", server), devicePublicKey, _ => false);
        c.Verify($"a signed file that does not work is rolled back: {broken.Outcome}",
            broken.Outcome == InstallOutcome.RolledBack && File.ReadAllBytes(store.CurrentPath).AsSpan().SequenceEqual(good));
        return Task.CompletedTask;
    }
}
