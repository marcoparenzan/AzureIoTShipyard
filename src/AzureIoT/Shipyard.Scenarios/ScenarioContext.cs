using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using AzureIoT.Device;
using AzureIoT.Pki;
using AzureIoT.Rest;
using DotNetAzureHarness.RestCore.Arm;
using DotNetAzureHarness.RestCore.Auth;
using DotNetAzureHarness.RestCore.Http;
using Fabric.Pipelines;
using Fabric.Rest;
using DotNetAzureHarness.Pki;
using DotNetAzureHarness.Rest;

namespace Shipyard.Scenarios;

/// <summary>Everything a scenario needs: clients, the project folder, the log and the verification counter.</summary>
public sealed class ScenarioContext
{
    private readonly ITokenProvider tokens;
    private readonly RestClient rest;
    private JsonNode? dps;

    /// <summary>Creates the context.</summary>
    public ScenarioContext(ScenarioSettings settings, string folder, RestClient rest, ITokenProvider tokens, Action<string> log)
    {
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        Folder = folder;
        this.rest = rest;
        this.tokens = tokens;
        Log = log;
        Arm = new ArmClient(rest, tokens);
        State = ScenarioState.Load(folder);
    }

    /// <summary>The project settings.</summary>
    public ScenarioSettings Settings { get; }

    /// <summary>The project folder (holds private keys: never inside a repository).</summary>
    public string Folder { get; }

    /// <summary>State shared between scenarios.</summary>
    public ScenarioState State { get; }

    /// <summary>Writes one line.</summary>
    public Action<string> Log { get; }

    /// <summary>Verifications that did not give the expected result.</summary>
    public int Failures { get; private set; }

    /// <summary>ARM client.</summary>
    public ArmClient Arm { get; }

    /// <summary>Resource groups.</summary>
    public ResourceGroups Groups => new(Arm, Settings.SubscriptionId);

    /// <summary>IoT Hub ARM.</summary>
    public IotHubs Hubs => new(Arm, Settings.SubscriptionId, Settings.ResourceGroup);

    /// <summary>DPS ARM.</summary>
    public ProvisioningServices Dps => new(Arm, Settings.SubscriptionId, Settings.ResourceGroup);

    /// <summary>ADR.</summary>
    public Adr Adr => new(Arm, Settings.SubscriptionId, Settings.ResourceGroup, Settings.AdrNamespace);

    /// <summary>Hub device identities.</summary>
    public HubDevices HubDevices => new(rest, tokens, Settings.HubHost);

    /// <summary>The DPS resource (read once).</summary>
    public async Task<JsonNode> DpsResourceAsync(CancellationToken ct) =>
        dps ??= await Dps.GetAsync(Settings.DpsName, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"DPS '{Settings.DpsName}' not found in {Settings.ResourceGroup}.");

    /// <summary>DPS service API.</summary>
    public async Task<DpsEnrollments> EnrollmentsAsync(CancellationToken ct)
    {
        var resource = await DpsResourceAsync(ct).ConfigureAwait(false);
        return new DpsEnrollments(rest, tokens, resource["properties"]!["serviceOperationsHostName"]!.GetValue<string>());
    }

    /// <summary>Event Grid namespaces.</summary>
    public AzureIoT.Rest.EventGrid EventGrid => new(Arm, Settings.SubscriptionId, Settings.ResourceGroup);

    /// <summary>The Eventstream to Eventhouse pipeline in the configured Fabric workspace.</summary>
    public async Task<(Workspace Workspace, EventstreamToEventhouse Pipeline)> FabricAsync(CancellationToken ct)
    {
        var name = Settings.FabricWorkspace is { Length: > 0 } w ? w : throw new InvalidOperationException("Set fabricWorkspace to use Fabric.");
        var fabric = new FabricClient(rest, tokens);
        var id = await Workspace.FindIdAsync(fabric, name, ct).ConfigureAwait(false)
                 ?? throw new InvalidOperationException($"Fabric workspace '{name}' not found.");
        var workspace = new Workspace(fabric, id);
        return (workspace, new EventstreamToEventhouse(workspace, rest, tokens));
    }

    /// <summary>Sends one message with the current credential.</summary>
    public Task<bool> SendTelemetryAsync(JsonNode message, CancellationToken ct) =>
        SendAsync(Require(State.Current, "S4"), message, ct);

    /// <summary>Object id and kind of the identity that runs the scenarios.</summary>
    public async Task<(string ObjectId, string Type)> CallerAsync(CancellationToken ct) =>
        Infrastructure.ReadCaller(await tokens.GetTokenAsync(Audiences.Arm, ct).ConfigureAwait(false));

    /// <summary>The fleet's bootstrap CA, created on first use and never regenerated.</summary>
    public CertificateAuthority BootstrapCa() =>
        CertificateAuthority.LoadOrCreate(Path.Combine(Folder, "bootstrap-ca-" + Settings.Group), $"DPS Bootstrap CA {Settings.Group}").Ca;

    /// <summary>Registers the device with a new key and CSR, saves them with the issued chain and makes that folder current.</summary>
    public async Task RegisterDeviceAsync(CancellationToken ct)
    {
        var relative = await RegisterAsync(Settings.DeviceId, ct).ConfigureAwait(false);
        State.Previous = State.Current;
        State.Current = relative;
        State.Save(Folder);
    }

    /// <summary>A new folder for the credential of a device, relative to the project folder.</summary>
    public static string CredentialFolder(string deviceId) => Path.Combine("devices", deviceId, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff"));

    /// <summary>
    /// Registers any device of the fleet through DPS with a new key and CSR and returns the folder, relative to the project,
    /// with its bootstrap credential, key and issued chain.
    /// </summary>
    public async Task<string> RegisterAsync(string deviceId, CancellationToken ct)
    {
        var relative = CredentialFolder(deviceId);
        var directory = Path.Combine(Folder, relative);
        var idScope = ProvisioningServices.IdScope(await DpsResourceAsync(ct).ConfigureAwait(false))
                      ?? throw new InvalidOperationException("The DPS has no ID scope.");

        using var ca = BootstrapCa();
        using var boot = ca.IssueBootstrapCredential(deviceId);
        using var csr = SigningRequest.Create(deviceId);
        boot.SaveAsBootstrap(directory);
        csr.Save(directory);
        using var bootCertificate = boot.WithPrivateKey();
        using var http = DeviceHttp.Create(bootCertificate);
        using var deviceRest = new RestClient(http, rest.Options);
        var registration = await new ProvisioningClient(deviceRest, idScope).RegisterAsync(deviceId, csr.Base64Der, ct: ct).ConfigureAwait(false);
        if (registration.IssuedChain.Count == 0)
            throw new InvalidOperationException("DPS assigned the device but issued no certificate: check the ADR issuer of the enrollment group.");
        IssuedChain.Save(directory, registration.IssuedChain);
        Log($"     registered {registration.DeviceId} on {registration.AssignedHub}, {registration.IssuedChain.Count} certificates, expires {registration.IssuedChain[0].NotAfter:yyyy-MM-dd}");
        return relative;
    }

    /// <summary>The device a certificate belongs to: the common name of its subject.</summary>
    public static string DeviceIdOf(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
    }

    /// <summary>Sends one message with a saved credential: true when the hub accepts it.</summary>
    public Task<bool> HubAcceptsAsync(string credentialFolder, CancellationToken ct) =>
        SendAsync(credentialFolder, new JsonObject { ["source"] = "shipyard-scenario" }, ct);

    private async Task<bool> SendAsync(string credentialFolder, JsonNode message, CancellationToken ct)
    {
        var directory = Path.Combine(Folder, credentialFolder);
        var chain = Pem.ReadCertificates(File.ReadAllText(Path.Combine(directory, PkiFiles.IssuedChain)));
        using var credential = new ClientCredential(EcKeys.ImportPem(File.ReadAllText(Path.Combine(directory, PkiFiles.DeviceKey))), chain[0]);
        using var certificate = credential.WithPrivateKey();
        using var http = DeviceHttp.Create(certificate);
        using var deviceRest = new RestClient(http, rest.Options);
        // The hub wants the device id of the certificate, which is not always the one of the scenarios.
        return await new HubTelemetry(deviceRest, Settings.HubHost, DeviceIdOf(chain[0]))
            .SendAsync(message, ct).ConfigureAwait(false);
    }

    /// <summary>Checks, retrying, that the hub accepts or refuses a credential; a wrong outcome counts as a failure.</summary>
    public async Task ExpectHubAsync(string label, string credentialFolder, bool accepted, CancellationToken ct, int maxSeconds = 120)
    {
        var watch = Stopwatch.StartNew();
        bool got;
        while (true)
        {
            got = await HubAcceptsAsync(credentialFolder, ct).ConfigureAwait(false);
            if (got == accepted || watch.Elapsed.TotalSeconds >= maxSeconds)
                break;
            await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        }

        Verify($"{label}: {(got ? "accepted" : "refused")} by the hub after {watch.Elapsed.TotalSeconds:0}s", got == accepted);
    }

    /// <summary>Logs a verification.</summary>
    public void Verify(string label, bool ok)
    {
        if (!ok)
            Failures++;
        Log($"{(ok ? "OK  " : "FAIL")} {label}");
    }

    /// <summary>The credential a scenario needs, with a clear message when an earlier scenario was not run.</summary>
    public static string Require(string? folder, string runFirst) =>
        folder ?? throw new InvalidOperationException($"Nothing to verify yet: run {runFirst} first.");

    /// <summary>The ADR name of the scenario device.</summary>
    public async Task<string> AdrDeviceNameAsync(CancellationToken ct) =>
        (await Adr.FindByExternalIdAsync(Settings.DeviceId, ct).ConfigureAwait(false))?["name"]?.GetValue<string>()
        ?? throw new InvalidOperationException($"'{Settings.DeviceId}' is not in ADR: run S4 first.");
}
