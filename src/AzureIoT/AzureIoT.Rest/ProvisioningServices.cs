using System.Text.Json.Nodes;
using DotNetAzureHarness.RestCore.Arm;
using DotNetAzureHarness.Rest;

namespace AzureIoT.Rest;

/// <summary>Device Provisioning Service ARM resource: <c>Microsoft.Devices/provisioningServices</c>. CA certificates are here; enrollments are in <see cref="DpsEnrollments"/>.</summary>
public sealed class ProvisioningServices(ArmClient arm, string subscriptionId, string resourceGroup)
{
    private string Path(string name) => ResourceId.Create(subscriptionId, resourceGroup, "Microsoft.Devices", "provisioningServices", name).ToString();

    /// <summary>The DPS, or null when it does not exist.</summary>
    public Task<JsonNode?> GetAsync(string name, CancellationToken ct = default) =>
        arm.GetOrNullAsync(Path(name), ApiVersions.ProvisioningServices, ct);

    /// <summary>Creates the DPS when missing (waits) and returns it. An existing one is returned unchanged.</summary>
    /// <param name="name">DPS name.</param>
    /// <param name="location">Azure region.</param>
    /// <param name="hubConnectionStrings">Optional hubs to link, as <c>(hostName, connectionString, location)</c>; empty for a DPS without hubs (the ADR mode).</param>
    /// <param name="tags">Optional tags.</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="systemIdentity">Give the DPS a system-assigned identity (needed to link it to ADR).</param>
    public async Task<JsonNode> EnsureAsync(string name, string location, IEnumerable<(string HostName, string ConnectionString, string Location)>? hubConnectionStrings = null, IReadOnlyDictionary<string, string>? tags = null, CancellationToken ct = default, bool systemIdentity = false)
    {
        var existing = await GetAsync(name, ct).ConfigureAwait(false);
        if (existing is not null)
            return existing;
        var properties = new JsonObject();
        var hubs = new JsonArray();
        foreach (var (host, connection, hubLocation) in hubConnectionStrings ?? [])
            hubs.Add(new JsonObject { ["connectionString"] = connection, ["location"] = hubLocation, ["name"] = host });
        if (hubs.Count > 0)
            properties["iotHubs"] = hubs;
        var body = new JsonObject
        {
            ["location"] = location,
            ["sku"] = new JsonObject { ["name"] = "S1", ["capacity"] = 1 },
            ["properties"] = properties,
        };
        if (tags is { Count: > 0 })
            body["tags"] = ArmTags.ToJson(tags);
        if (systemIdentity)
            body["identity"] = new JsonObject { ["type"] = "SystemAssigned" };
        return (await arm.PutAsync(Path(name), ApiVersions.ProvisioningServices, body, ct).ConfigureAwait(false))!;
    }

    /// <summary>Links a hub to an existing DPS (classic allocation, not for a DPS linked to ADR). False when already linked.</summary>
    public async Task<bool> LinkHubAsync(string name, string hostName, string connectionString, string location, CancellationToken ct = default)
    {
        var dps = (await GetAsync(name, ct).ConfigureAwait(false))?.AsObject() ?? throw new InvalidOperationException($"DPS '{name}' not found.");
        var properties = (dps["properties"] ??= new JsonObject()).AsObject();
        var hubs = (properties["iotHubs"] ??= new JsonArray()).AsArray();
        if (hubs.Any(h => string.Equals(h?["name"]?.GetValue<string>(), hostName, StringComparison.OrdinalIgnoreCase)))
            return false;
        hubs.Add(new JsonObject { ["connectionString"] = connectionString, ["location"] = location, ["name"] = hostName });
        await arm.PutAsync(Path(name), ApiVersions.ProvisioningServices, dps, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Deletes the DPS and waits. False when it did not exist.</summary>
    public Task<bool> DeleteAsync(string name, CancellationToken ct = default) =>
        arm.DeleteAsync(Path(name), ApiVersions.ProvisioningServices, ct);

    private string CertificatePath(string dps, string certificate) => Path(dps) + "/certificates/" + Uri.EscapeDataString(certificate);

    private static Dictionary<string, string> IfMatch(JsonNode? certificate) =>
        new() { ["If-Match"] = certificate?["etag"]?.GetValue<string>() ?? throw new InvalidOperationException("the certificate resource has no etag") };

    /// <summary>A CA certificate of the DPS, or null. <c>properties.isVerified</c> tells whether possession was proved.</summary>
    public Task<JsonNode?> GetCertificateAsync(string dps, string certificate, CancellationToken ct = default) =>
        arm.GetOrNullAsync(CertificatePath(dps, certificate), ApiVersions.DpsCertificates, ct);

    /// <summary>Uploads (or replaces) a CA certificate: only the public part, DER in base64.</summary>
    public async Task<JsonNode> UploadCertificateAsync(string dps, string certificate, byte[] der, CancellationToken ct = default)
    {
        var body = new JsonObject { ["properties"] = new JsonObject { ["certificate"] = Convert.ToBase64String(der) } };
        return (await arm.PutAsync(CertificatePath(dps, certificate), ApiVersions.DpsCertificates, body, ct).ConfigureAwait(false))!;
    }

    /// <summary>Asks DPS for the code that must become the CN of the verification certificate.</summary>
    public async Task<string> GenerateVerificationCodeAsync(string dps, string certificate, CancellationToken ct = default)
    {
        var current = await GetCertificateAsync(dps, certificate, ct).ConfigureAwait(false) ?? throw new InvalidOperationException($"certificate '{certificate}' not found");
        var result = await arm.PostAsync(CertificatePath(dps, certificate) + "/generateVerificationCode", ApiVersions.DpsCertificates, null, IfMatch(current), ct).ConfigureAwait(false);
        return result?["properties"]?["verificationCode"]?.GetValue<string>() ?? throw new InvalidOperationException("DPS returned no verification code");
    }

    /// <summary>Sends the verification certificate (signed by the CA, CN = code): proof of possession of the CA key.</summary>
    public async Task<JsonNode> VerifyCertificateAsync(string dps, string certificate, byte[] verificationDer, CancellationToken ct = default)
    {
        var current = await GetCertificateAsync(dps, certificate, ct).ConfigureAwait(false) ?? throw new InvalidOperationException($"certificate '{certificate}' not found");
        var body = new JsonObject { ["certificate"] = Convert.ToBase64String(verificationDer) };
        return (await arm.PostAsync(CertificatePath(dps, certificate) + "/verify", ApiVersions.DpsCertificates, body, IfMatch(current), ct).ConfigureAwait(false))!;
    }

    /// <summary>Deletes a CA certificate. False when it did not exist.</summary>
    public async Task<bool> DeleteCertificateAsync(string dps, string certificate, CancellationToken ct = default)
    {
        var current = await GetCertificateAsync(dps, certificate, ct).ConfigureAwait(false);
        return current is not null && await arm.DeleteAsync(CertificatePath(dps, certificate), ApiVersions.DpsCertificates, IfMatch(current), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Uploads a CA and proves possession of its key, unless it is already verified (idempotent).
    /// </summary>
    /// <param name="dps">DPS name.</param>
    /// <param name="certificate">Certificate resource name.</param>
    /// <param name="caDer">The CA certificate (public), DER.</param>
    /// <param name="sign">Receives the verification code and returns the DER of a certificate with CN = code, signed by the CA.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<JsonNode> EnsureVerifiedCaAsync(string dps, string certificate, byte[] caDer, Func<string, byte[]> sign, CancellationToken ct = default)
    {
        var current = await GetCertificateAsync(dps, certificate, ct).ConfigureAwait(false);
        if (current?["properties"]?["isVerified"]?.GetValue<bool>() == true)
            return current;
        if (current is null)
            await UploadCertificateAsync(dps, certificate, caDer, ct).ConfigureAwait(false);
        var code = await GenerateVerificationCodeAsync(dps, certificate, ct).ConfigureAwait(false);
        return await VerifyCertificateAsync(dps, certificate, sign(code), ct).ConfigureAwait(false);
    }

    /// <summary>The ID scope of the DPS from the resource, or null.</summary>
    public static string? IdScope(JsonNode? dps) => dps?["properties"]?["idScope"]?.GetValue<string>();
}
