using System.Text.Json.Nodes;
using DotNetAzureHarness.RestCore.Auth;
using DotNetAzureHarness.RestCore.Http;

namespace AzureIoT.Rest;

/// <summary>The ADR certificate authority and policy that issue the operational certificate to devices of a group.</summary>
public sealed record AdrIssuer(string Namespace, string CertificateAuthority, string CertificatePolicy);

/// <summary>
/// DPS service API: enrollment groups (data plane, <c>{dps}.azure-devices-provisioning.net</c>) with an Entra token.
/// The identity needs a DPS data role (for example "Device Provisioning Service Data Contributor"): being Owner is not enough.
/// </summary>
public sealed class DpsEnrollments
{
    /// <summary>The token resource of the DPS service API.</summary>
    public const string Audience = "https://azure-devices-provisioning.net";

    private readonly RestClient rest;
    private readonly RestAuth auth;
    private readonly string host;

    /// <summary>Creates the client.</summary>
    /// <param name="rest">The HTTP pipeline.</param>
    /// <param name="tokens">Token provider.</param>
    /// <param name="serviceHost">The DPS service host, <c>properties.serviceOperationsHostName</c> of the ARM resource.</param>
    public DpsEnrollments(RestClient rest, ITokenProvider tokens, string serviceHost)
    {
        this.rest = rest ?? throw new ArgumentNullException(nameof(rest));
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceHost);
        auth = RestAuth.Bearer(tokens, Audience);
        host = serviceHost;
    }

    private Uri GroupUri(string id) => new($"https://{host}/enrollmentGroups/{Uri.EscapeDataString(id)}?api-version={ApiVersions.DpsService}");

    /// <summary>One enrollment group, or null.</summary>
    public async Task<JsonNode?> GetGroupAsync(string id, CancellationToken ct = default)
    {
        var response = await rest.SendAsync(new RestRequest(HttpMethod.Get, GroupUri(id)) { Auth = auth, AcceptStatus = [404] }, ct).ConfigureAwait(false);
        return response.StatusCode == 404 ? null : response.Json();
    }

    /// <summary>Creates a group with X.509 CA attestation when missing; an existing group is returned unchanged.</summary>
    /// <param name="id">Enrollment group id.</param>
    /// <param name="caReference">Name of a verified CA certificate of the same DPS.</param>
    /// <param name="issuer">ADR issuance: the devices get an operational certificate from the CSR they send.</param>
    /// <param name="hubs">Linked hubs for static allocation; empty keeps the DPS default policy.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<JsonNode> EnsureX509CaGroupAsync(string id, string caReference, AdrIssuer? issuer = null, IReadOnlyList<string>? hubs = null, CancellationToken ct = default)
    {
        var existing = await GetGroupAsync(id, ct).ConfigureAwait(false);
        if (existing is not null)
            return existing;
        var body = new JsonObject
        {
            ["enrollmentGroupId"] = id,
            ["attestation"] = new JsonObject
            {
                ["type"] = "x509",
                ["x509"] = new JsonObject { ["caReferences"] = new JsonObject { ["primary"] = caReference } },
            },
            ["provisioningStatus"] = "enabled",
        };
        if (issuer is not null)
        {
            body["namespaceName"] = issuer.Namespace;
            body["certificateAuthorityName"] = issuer.CertificateAuthority;
            body["certificatePolicyName"] = issuer.CertificatePolicy;
        }

        if (hubs is { Count: > 0 })
        {
            body["allocationPolicy"] = "static";
            body["iotHubs"] = new JsonArray([.. hubs.Select(h => (JsonNode)h)]);
        }

        var response = await rest.SendAsync(RestRequest.Json(HttpMethod.Put, GroupUri(id), body, auth), ct).ConfigureAwait(false);
        return response.Json()!;
    }

    /// <summary>The registration record of a device (status, assigned hub), or null.</summary>
    public async Task<JsonNode?> GetRegistrationAsync(string registrationId, CancellationToken ct = default)
    {
        var uri = new Uri($"https://{host}/registrations/{Uri.EscapeDataString(registrationId)}?api-version={ApiVersions.DpsService}");
        var response = await rest.SendAsync(new RestRequest(HttpMethod.Get, uri) { Auth = auth, AcceptStatus = [404] }, ct).ConfigureAwait(false);
        return response.StatusCode == 404 ? null : response.Json();
    }

    /// <summary>Deletes the registration record of a device. False when there was none.</summary>
    public async Task<bool> DeleteRegistrationAsync(string registrationId, CancellationToken ct = default)
    {
        var uri = new Uri($"https://{host}/registrations/{Uri.EscapeDataString(registrationId)}?api-version={ApiVersions.DpsService}");
        var response = await rest.SendAsync(new RestRequest(HttpMethod.Delete, uri) { Auth = auth, AcceptStatus = [404] }, ct).ConfigureAwait(false);
        return response.StatusCode != 404;
    }

    /// <summary>Deletes a group. False when it did not exist.</summary>
    public async Task<bool> DeleteGroupAsync(string id, CancellationToken ct = default)
    {
        var response = await rest.SendAsync(new RestRequest(HttpMethod.Delete, GroupUri(id)) { Auth = auth, AcceptStatus = [404] }, ct).ConfigureAwait(false);
        return response.StatusCode != 404;
    }
}
