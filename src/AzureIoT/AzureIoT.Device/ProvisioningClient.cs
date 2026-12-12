using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using AzureIoT.Pki;
using DotNetAzureHarness.RestCore.Http;

namespace AzureIoT.Device;

/// <summary>What DPS answered for a registration.</summary>
/// <param name="DeviceId">Device id on the hub.</param>
/// <param name="AssignedHub">Hub host name.</param>
/// <param name="IssuedChain">Certificates issued for the CSR (leaf first); empty without a CSR.</param>
/// <param name="Raw">The whole <c>registrationState</c>.</param>
public sealed record Registration(string DeviceId, string AssignedHub, IReadOnlyList<X509Certificate2> IssuedChain, JsonNode Raw);

/// <summary>A registration that DPS refused or could not complete.</summary>
public sealed class RegistrationFailedException(string status, string? code, string? message)
    : Exception($"DPS registration {status}" + (code is null ? "" : $" ({code})") + (message is null ? "" : $": {message}"))
{
    /// <summary>The registration status (<c>failed</c>, <c>disabled</c>...).</summary>
    public string Status { get; } = status;

    /// <summary>The DPS error code.</summary>
    public string? ErrorCode { get; } = code;
}

/// <summary>
/// The device side of DPS over HTTPS with X.509: register, then poll the operation. The client certificate is in the
/// <see cref="RestClient"/>'s HttpClient (see <see cref="DeviceHttp"/>).
/// </summary>
public sealed class ProvisioningClient
{
    /// <summary>api-version of the device registration with a certificate request (also used by Forge).</summary>
    public const string ApiVersion = "2026-11-01";

    private readonly RestClient rest;
    private readonly string idScope;
    private readonly string endpoint;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;

    /// <summary>Creates the client.</summary>
    public ProvisioningClient(RestClient rest, string idScope, string endpoint = "global.azure-devices-provisioning.net", Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        this.rest = rest ?? throw new ArgumentNullException(nameof(rest));
        ArgumentException.ThrowIfNullOrWhiteSpace(idScope);
        this.idScope = idScope;
        this.endpoint = endpoint;
        this.delay = delay ?? Task.Delay;
    }

    private Uri At(string registrationId, string tail) =>
        new($"https://{endpoint}/{Uri.EscapeDataString(idScope)}/registrations/{Uri.EscapeDataString(registrationId)}/{tail}?api-version={ApiVersion}");

    /// <summary>Registers and waits for the assignment.</summary>
    /// <param name="registrationId">The registration id, the CN of the certificate.</param>
    /// <param name="csrBase64">Base64 DER certificate request, when ADR must issue an operational certificate.</param>
    /// <param name="timeout">Maximum wait. Default 2 minutes.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<Registration> RegisterAsync(string registrationId, string? csrBase64 = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registrationId);
        var body = new JsonObject { ["registrationId"] = registrationId };
        if (csrBase64 is not null)
            body["csr"] = csrBase64;
        var response = await rest.SendAsync(RestRequest.Json(HttpMethod.Put, At(registrationId, "register"), body, RestAuth.None), ct).ConfigureAwait(false);

        var waited = TimeSpan.Zero;
        var limit = timeout ?? TimeSpan.FromMinutes(2);
        while (true)
        {
            var json = response.Json() ?? throw new RegistrationFailedException("failed", null, "empty answer");
            var state = json["registrationState"] ?? json;
            var status = json["status"]?.GetValue<string>() ?? state["status"]?.GetValue<string>();
            if (status == "assigned")
            {
                var hub = state["assignedHub"]?.GetValue<string>();
                var device = state["deviceId"]?.GetValue<string>();
                if (hub is null || device is null)
                    throw new RegistrationFailedException(status, null, "assignment without hub or device id");
                var (chain, _) = IssuedChain.FromRegistration(state.ToJsonString());
                return new Registration(device, hub, chain, state);
            }

            var operation = json["operationId"]?.GetValue<string>();
            if (status is not ("assigning" or "unassigned") || operation is null)
                throw new RegistrationFailedException(status ?? "unknown", state["errorCode"]?.ToString(), state["errorMessage"]?.GetValue<string>());

            var wait = TimeSpan.FromSeconds(Math.Clamp(int.TryParse(response.Header("Retry-After"), out var s) ? s : 2, 1, 60));
            waited += wait;
            if (waited > limit)
                throw new TimeoutException($"DPS registration still '{status}' after {limit}.");
            await delay(wait, ct).ConfigureAwait(false);
            response = await rest.SendAsync(new RestRequest(HttpMethod.Get, At(registrationId, "operations/" + Uri.EscapeDataString(operation))), ct).ConfigureAwait(false);
        }
    }
}
