using System.Text.Json.Nodes;
using Adr = AzureIoT.Rest.Adr;
using DotNetAzureHarness.Operations;
using DotNetAzureHarness.Rest;
using DotNetAzureHarness.RestCore.Arm;

namespace Shipyard.Edge;

/// <summary>From a Windows machine to Azure IoT Operations: k3s in WSL, Azure Arc, the AIO instance and its devices.</summary>
public sealed class EdgeModule : IHarnessModule
{
    private const string K3s = "k3s in WSL";
    private const string Arc = "Azure Arc";
    private const string Aio = "IoT Operations";
    private const string Devices = "IoT Operations devices";
    private const string Removal = "Edge removal";

    private const string KeyVaultApi = "2023-07-01";
    private const string IdentityApi = "2024-11-30";
    // The first GA version that returns the OIDC issuer.
    private const string ArcApi = "2026-05-01";
    private const string CustomLocationsAppId = "bc313c14-388c-4e7d-a58e-70017303ee3b"; // public id of the Microsoft application
    private const string CustomLocationApi = "2021-08-15";
    private const string InstanceApi = "2026-10-01";
    // The IoT Operations cluster refuses devices with a newer version than the ones its extension enables (2026-11-01 failed).
    private const string DeviceRegistryApi = "2026-04-01";
    private const string StorageApi = "2025-08-01";
    private const string SchemaRegistryApi = "2026-04-01";
    private const string StorageBlobDataContributor = "ba92f5b4-2d11-453d-a403-e96b0029c9fe"; // built-in role
    private const string SchemaContainer = "schemaregistry";
    private const string AioNamespace = "azure-iot-operations";

    private static readonly string[] Providers =
        ["Microsoft.ExtendedLocation", "Microsoft.Kubernetes", "Microsoft.KubernetesConfiguration", "Microsoft.IoTOperations", "Microsoft.DeviceRegistry", "Microsoft.SecretSyncController", "Microsoft.KeyVault", "Microsoft.ManagedIdentity", "Microsoft.Storage"];

    private readonly Wsl wsl;
    private readonly AzureCli az;
    private readonly Func<string, IEdgeCluster> cluster;
    private readonly string home;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;

    /// <summary>The module on this machine.</summary>
    public EdgeModule() : this(Processes.RunAsync, path => new KubeCluster(path), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
    {
    }

    /// <summary>The module with the machine replaced (tests).</summary>
    public EdgeModule(ProcessRunner run, Func<string, IEdgeCluster> cluster, string home, Func<TimeSpan, CancellationToken, Task>? delay = null,
        (string File, string[] Prefix)? azureCli = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        wsl = new Wsl(run);
        az = new AzureCli(run, azureCli);
        this.cluster = cluster ?? throw new ArgumentNullException(nameof(cluster));
        this.home = home;
        this.delay = delay ?? Task.Delay;
        Operations = [.. Machine(), .. Connect(), .. Deploy(), .. ManageDevices(), .. Remove()];
    }

    /// <inheritdoc />
    public string Id => "edge";

    /// <inheritdoc />
    public string Title => "Edge (k3s, Arc, IoT Operations)";

    /// <inheritdoc />
    public IReadOnlyList<HarnessOperation> Operations { get; }

    /// <summary>The kubeconfig of the k3s of a distribution: a file of its own, the user's <c>config</c> is never touched.</summary>
    public string Kubeconfig(string distro) => Path.Combine(home, ".kube", $"k3s-{Wsl.Distro(distro)}.yaml");

    // ---- parameters ------------------------------------------------------------------------------------------------

    private OperationParameter Distro() => new("edge.distro", "WSL distribution")
    {
        Default = "Ubuntu-26.04",
        Suggest = async (_, ct) => await wsl.DistributionsAsync(ct) ?? [],
    };

    private static OperationParameter Group() => new("edge.resourceGroup", "Edge resource group")
    {
        Naming = Rule("edgeResourceGroup", "aio", 90),
        Suggest = (c, ct) => NamesAsync(c.Arm.ListAsync($"/subscriptions/{c.SubscriptionId}/resourcegroups", ApiVersions.ResourceGroups, ct)),
    };

    private static OperationParameter Location() => new("edge.location", "Edge region") { Default = "westeurope", Help = "IoT Operations is not available in every region." };

    private static OperationParameter Cluster() => Named("cluster", "Arc cluster name");

    private static OperationParameter Instance() => Named("instance", "IoT Operations instance");

    private static OperationParameter Named(string key, string label) => new("edge." + key, label) { Naming = RuleOf(key) };

    private static NameRule Rule(string kind, string code, int maxLength) =>
        new(kind, "{project}" + code + "{env}{region}") { MaxLength = maxLength, RegionKey = "edge.location" };

    // The names this module creates; the other values it asks for are not names of resources.
    private static NameRule? RuleOf(string key) => key switch
    {
        "cluster" => Rule("arcCluster", "arc", 63),
        "instance" => Rule("iotOperationsInstance", "aio", 63),
        "customLocation" => Rule("customLocation", "cl", 63),
        "keyVault" => Rule("keyVault", "kv", 24) with { StartsWithLetter = true },
        "secretsIdentity" => Rule("secretsIdentity", "secrets", 128),
        "opsIdentity" => Rule("instanceIdentity", "ops", 128),
        "storageAccount" => Rule("storageAccount", "st", 24) with { Compact = true },
        "schemaRegistry" => Rule("schemaRegistry", "sr", 63),
        "namespace" => Rule("edgeNamespace", "adr", 63),
        _ => null,
    };

    // ---- k3s -------------------------------------------------------------------------------------------------------

    private IEnumerable<HarnessOperation> Machine()
    {
        yield return new()
        {
            Id = "edge.wsl", Group = K3s, Title = "1. Distribution and Linux user",
            Description = "Installs the WSL distribution when missing and creates its default user with sudo. An existing user is kept.",
            Confirmation = "It can install a WSL distribution on this machine and give its new user sudo without a password.",
            Parameters = [Distro(), Named("user", "Linux user") with { Default = DefaultUser() }],
            RunAsync = PrepareDistributionAsync,
        };
        yield return new()
        {
            Id = "edge.k3s", Group = K3s, Title = "2. Install k3s",
            Description = "Installs k3s, waits for the node, writes a kubeconfig for Windows and keeps the distribution on.",
            Confirmation = "It installs k3s in the distribution (script of get.k3s.io, as root) and creates a scheduled task that keeps WSL running.",
            Parameters = [Distro()],
            RunAsync = InstallK3sAsync,
        };
        yield return new()
        {
            Id = "edge.status", Group = K3s, Title = "Cluster status",
            Description = "Nodes and pods, read through the Kubernetes API.",
            Parameters = [Distro()],
            RunAsync = async (c, ct) =>
            {
                var k = Kube(c);
                var (ready, total) = await k.NodesAsync(ct);
                return $"Nodes ready {ready}/{total}; {await k.PodSummaryAsync(ct)}.";
            },
        };
    }

    private static string DefaultUser()
    {
        var name = new string([.. Environment.UserName.ToLowerInvariant().Where(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-')]);
        return name.Length > 0 && (char.IsAsciiLetter(name[0]) || name[0] == '_') && name != "root" ? name : "shipyard";
    }

    private async Task<string> PrepareDistributionAsync(OperationContext c, CancellationToken ct)
    {
        var distro = Wsl.Distro(c["edge.distro"]);
        var user = Wsl.User(c["edge.user"]);
        var wslThere = await wsl.IsInstalledAsync(ct);
        var installed = wslThere ? await wsl.DistributionsAsync(ct) ?? [] : [];
        if (!installed.Contains(distro, StringComparer.OrdinalIgnoreCase))
        {
            // --no-launch: no first start that asks for a name and a password.
            if (await wsl.CommandAsync(["--install", distro, "--no-launch"], c.Log, ct) != 0)
                throw new InvalidOperationException($"WSL did not install {distro}. Start the application as administrator and check the name with 'wsl --list --online'.");
            if (!wslThere)
                return $"WSL and {distro} are installed: restart Windows, then run this again to create the user.";
        }

        var existing = (await wsl.ReadAsync(distro, "id -un", ct)).Trim();
        if (existing.Length > 0 && existing != "root")
            return $"{distro} is ready, default user {existing}.";

        // The user name is validated above: it cannot break out of the quotes.
        var script = """
            set -e
            u='@USER@'
            id -u "$u" >/dev/null 2>&1 || useradd -m -s /bin/bash -G sudo "$u"
            printf '%s ALL=(ALL) NOPASSWD:ALL\n' "$u" > "/etc/sudoers.d/90-shipyard-$u"
            chmod 0440 "/etc/sudoers.d/90-shipyard-$u"
            visudo -cf "/etc/sudoers.d/90-shipyard-$u" >/dev/null
            touch /etc/wsl.conf
            if grep -q '^\[user\]' /etc/wsl.conf; then
              sed -i "/^\[user\]/,/^\[/{s/^default=.*/default=$u/}" /etc/wsl.conf
              grep -q '^default=' /etc/wsl.conf || sed -i "/^\[user\]/a default=$u" /etc/wsl.conf
            else printf '\n[user]\ndefault=%s\n' "$u" >> /etc/wsl.conf; fi
            """.Replace("@USER@", user, StringComparison.Ordinal);
        await wsl.ScriptAsync(distro, script, c.Log, ct, asRoot: true);
        // wsl.conf is read at start.
        await wsl.CommandAsync(["--manage", distro, "--set-default-user", user], c.Log, ct);
        await wsl.CommandAsync(["--terminate", distro], c.Log, ct);
        var check = (await wsl.ReadAsync(distro, "id -un", ct)).Trim();
        return check == user ? $"{distro} is ready, default user {user}." : throw new InvalidOperationException($"The default user of {distro} is '{check}', not '{user}'.");
    }

    private async Task<string> InstallK3sAsync(OperationContext c, CancellationToken ct)
    {
        var distro = Wsl.Distro(c["edge.distro"]);
        await wsl.ScriptAsync(distro, """
            set -eo pipefail
            curl -sfL https://get.k3s.io | INSTALL_K3S_EXEC="--write-kubeconfig-mode 644" sh -
            # After a restart of WSL the service can be found disabled and stopped: enable it explicitly and check.
            systemctl enable --now k3s
            test "$(systemctl is-enabled k3s)" = enabled
            # Limits asked by IoT Operations.
            printf '%s\n' fs.inotify.max_user_instances=8192 fs.inotify.max_user_watches=524288 fs.file-max=100000 > /etc/sysctl.d/90-shipyard-k3s.conf
            sysctl -q -p /etc/sysctl.d/90-shipyard-k3s.conf
            """, c.Log, ct, asRoot: true);

        // Read, not logged: the kubeconfig holds the administrator key of the cluster.
        var config = await wsl.ReadAsync(distro, "cat /etc/rancher/k3s/k3s.yaml", ct, asRoot: true);
        if (!config.Contains("apiVersion", StringComparison.Ordinal))
            throw new InvalidOperationException("The kubeconfig of k3s could not be read.");
        var path = Kubeconfig(distro);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // WSL forwards localhost: the server address https://127.0.0.1:6443 works from Windows as it is.
        await File.WriteAllTextAsync(path, config + "\n", ct);
        c.Log($"Kubeconfig: {path}");

        await wsl.KeepAliveAsync(distro, c.Log, ct);
        await WaitForNodeAsync(c, distro, ct);
        return $"k3s is running in {distro}.";
    }

    private async Task WaitForNodeAsync(OperationContext c, string distro, CancellationToken ct)
    {
        var k = cluster(Kubeconfig(distro));
        for (var attempt = 0; attempt < 80; attempt++)
        {
            try
            {
                var (ready, total) = await k.NodesAsync(ct);
                if (ready > 0)
                    return;
                c.Log($"Nodes ready {ready}/{total}.");
            }
            catch (Exception ex) when (ex is HttpRequestException or k8s.Autorest.HttpOperationException)
            {
                c.Log("The API of k3s does not answer yet.");
            }

            await delay(TimeSpan.FromSeconds(3), ct);
        }

        throw new TimeoutException($"k3s does not answer: check 'systemctl status k3s' in {distro}.");
    }

    private IEdgeCluster Kube(OperationContext c)
    {
        var path = Kubeconfig(c["edge.distro"]);
        return File.Exists(path) ? cluster(path) : throw new InvalidOperationException($"No kubeconfig {path}: run 'Install k3s' first.");
    }

    // ---- Arc -------------------------------------------------------------------------------------------------------

    private IEnumerable<HarnessOperation> Connect()
    {
        yield return new()
        {
            Id = "edge.prepare", Group = Arc, Title = "3. Providers and resource group",
            Description = "Registers the resource providers of Arc and IoT Operations and creates the edge resource group.",
            Parameters = [Group(), Location()],
            RunAsync = async (c, ct) =>
            {
                var groups = new ResourceGroups(c.Arm, c.SubscriptionId);
                foreach (var provider in Providers)
                {
                    if (await groups.ProviderStateAsync(provider, ct) != "Registered")
                    {
                        await groups.RegisterProviderAsync(provider, ct);
                        c.Log($"Registering {provider}.");
                    }
                }

                await groups.EnsureAsync(c["edge.resourceGroup"], c["edge.location"], ct: ct);
                return $"Resource group {c["edge.resourceGroup"]} is ready.";
            },
        };
        yield return new()
        {
            Id = "edge.arc", Group = Arc, Title = "4. Connect the cluster",
            Description = "Connects k3s to Azure Arc with OIDC issuer and workload identity, then enables cluster connect and custom locations (Azure CLI).",
            Confirmation = "It installs the Arc agents in the cluster, creates a connected cluster in Azure and restarts k3s.",
            Parameters = [Distro(), Group(), Location(), Cluster()],
            RunAsync = async (c, ct) =>
            {
                await CheckRegionAsync(c, c["edge.location"], ct);
                Kube(c);
                await WaitForNodeAsync(c, c["edge.distro"], ct);
                string[] target =
                [
                    "--name", c["edge.cluster"], "--resource-group", c["edge.resourceGroup"], "--subscription", c.SubscriptionId,
                    "--kube-config", Kubeconfig(c["edge.distro"]), "--enable-oidc-issuer", "--enable-workload-identity",
                ];
                await az.RunAsync(["extension", "add", "--upgrade", "--name", "connectedk8s", "--yes"], c.Log, ct);
                // As in the documentation of IoT Operations: the agents are upgraded by hand.
                if (await ArcAsync(c, ct) is null)
                    await az.RunAsync(["connectedk8s", "connect", "--location", c["edge.location"], "--disable-auto-upgrade", .. target], c.Log, ct);
                await az.RunAsync(["connectedk8s", "update", "--auto-upgrade", "false", .. target], c.Log, ct);
                await UseArcIssuerAsync(c, ct);
                await EnableCustomLocationsAsync(c, ct);
                return $"{c["edge.cluster"]} is connected to Arc and ready for IoT Operations.";
            },
        };
    }

    /// <summary>Workload identity works only when k3s signs the service account tokens as the issuer that Arc publishes.</summary>
    private async Task UseArcIssuerAsync(OperationContext c, CancellationToken ct)
    {
        string? issuer = null;
        for (var attempt = 0; attempt < 30 && issuer is null; attempt++)
        {
            if (attempt > 0)
                await delay(TimeSpan.FromSeconds(10), ct);
            issuer = (await ArcAsync(c, ct))?["properties"]?["oidcIssuerProfile"]?["issuerUrl"]?.GetValue<string>();
        }

        // It goes into a shell script between quotes: accept only a plain https address.
        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps || issuer!.AsSpan().IndexOfAny("'\"\\ \r\n") >= 0)
            throw new InvalidOperationException($"Azure gives no OIDC issuer for {c["edge.cluster"]}.");

        // A file of our own in config.yaml.d: an existing config.yaml is left as it is.
        await wsl.ScriptAsync(c["edge.distro"], """
            set -e
            f=/etc/rancher/k3s/config.yaml.d/90-shipyard-arc.yaml
            new="$(printf 'kube-apiserver-arg:\n - service-account-issuer=%s\n - service-account-max-token-expiration=24h' '@ISSUER@')"
            if [ "$(cat "$f" 2>/dev/null)" = "$new" ]; then echo 'k3s already uses the Arc issuer.'; exit 0; fi
            mkdir -p "$(dirname "$f")"
            printf '%s\n' "$new" > "$f"
            systemctl restart k3s
            echo 'k3s restarted with the Arc issuer.'
            """.Replace("@ISSUER@", issuer, StringComparison.Ordinal), c.Log, ct, asRoot: true);
        await WaitForNodeAsync(c, c["edge.distro"], ct);
    }

    private async Task EnableCustomLocationsAsync(OperationContext c, CancellationToken ct)
    {
        // The object id of the application in this tenant.
        var lines = new List<string>();
        await az.RunAsync(["ad", "sp", "show", "--id", CustomLocationsAppId, "--query", "id", "-o", "tsv", "--only-show-errors"], lines.Add, ct);
        var objectId = lines.Select(l => l.Trim()).LastOrDefault(l => Guid.TryParse(l, out _))
                       ?? throw new InvalidOperationException("The object id of the Custom Locations application could not be read from Microsoft Entra.");
        await az.RunAsync(["connectedk8s", "enable-features", "--name", c["edge.cluster"], "--resource-group", c["edge.resourceGroup"], "--subscription", c.SubscriptionId,
            "--kube-config", Kubeconfig(c["edge.distro"]), "--custom-locations-oid", objectId, "--features", "cluster-connect", "custom-locations"], c.Log, ct);
    }

    private static Task<JsonNode?> ArcAsync(OperationContext c, CancellationToken ct) =>
        c.Arm.GetOrNullAsync(IdOf(c, "Microsoft.Kubernetes", "connectedClusters", c["edge.cluster"]), ArcApi, ct);

    /// <summary>The AIO extension goes to the region of the Arc cluster and does not exist everywhere: check before, not at the end.</summary>
    private static async Task CheckRegionAsync(OperationContext c, string region, CancellationToken ct)
    {
        var provider = await c.Arm.GetOrNullAsync($"/subscriptions/{c.SubscriptionId}/providers/Microsoft.IoTOperations", ApiVersions.Providers, ct);
        var locations = provider?["resourceTypes"]?.AsArray().FirstOrDefault(t => t?["resourceType"]?.GetValue<string>() == "instances")?["locations"]?.AsArray()
            .Select(l => l!.GetValue<string>().Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant()).ToList();
        if (locations is null or { Count: 0 })
            c.Log($"The regions of IoT Operations could not be read: '{region}' is not checked.");
        else if (!locations.Contains(region.ToLowerInvariant()))
            throw new InvalidOperationException($"IoT Operations is not available in '{region}'. Available: {string.Join(", ", locations)}.");
    }

    // ---- IoT Operations --------------------------------------------------------------------------------------------

    private IEnumerable<HarnessOperation> Deploy()
    {
        yield return new()
        {
            Id = "edge.keyvault", Group = Aio, Title = "5. Key Vault",
            Description = "Creates the Key Vault (with role-based access) when it is missing.",
            Parameters = [Group(), Location(), Named("keyVault", "Key Vault")],
            RunAsync = async (c, ct) =>
            {
                var path = IdOf(c, "Microsoft.KeyVault", "vaults", c["edge.keyVault"]);
                if (await c.Arm.GetOrNullAsync(path, KeyVaultApi, ct) is not null)
                    return $"Key Vault {c["edge.keyVault"]} already exists.";
                var subscription = await c.Arm.GetAsync($"/subscriptions/{c.SubscriptionId}", "2022-12-01", ct);
                await c.Arm.PutAsync(path, KeyVaultApi, new JsonObject
                {
                    ["location"] = c["edge.location"],
                    ["properties"] = new JsonObject
                    {
                        ["tenantId"] = subscription!["tenantId"]!.GetValue<string>(),
                        ["sku"] = new JsonObject { ["family"] = "A", ["name"] = "standard" },
                        ["enableRbacAuthorization"] = true,
                        ["accessPolicies"] = new JsonArray(),
                    },
                }, ct);
                return $"Key Vault {c["edge.keyVault"]} created.";
            },
        };
        yield return new()
        {
            Id = "edge.identities", Group = Aio, Title = "6. Managed identities",
            Description = "Creates the identity of secret sync (Contributor on the Key Vault) and the identity of the instance.",
            Parameters = [Group(), Location(), Named("keyVault", "Key Vault"), Named("secretsIdentity", "Secret sync identity"), Named("opsIdentity", "Instance identity")],
            RunAsync = async (c, ct) =>
            {
                var secrets = await IdentityAsync(c, c["edge.secretsIdentity"], ct);
                await IdentityAsync(c, c["edge.opsIdentity"], ct);
                var principal = secrets["properties"]!["principalId"]!.GetValue<string>();
                var created = await new RoleAssignments(c.Arm, c.SubscriptionId)
                    .EnsureAsync(IdOf(c, "Microsoft.KeyVault", "vaults", c["edge.keyVault"]), RoleAssignments.Contributor, principal, "ServicePrincipal", ct);
                return $"Identities ready; role on the Key Vault {(created ? "assigned" : "already there")}.";
            },
        };
        yield return new()
        {
            Id = "edge.registry", Group = Aio, Title = "7. Schema registry and namespace",
            Description = "Creates what the instance asks for: the Device Registry namespace, and the schema registry with its storage account.",
            Confirmation = "It creates a storage account, a schema registry and a Device Registry namespace, and gives the registry access to its container.",
            Parameters =
            [
                Group(), Location(), Named("storageAccount", "Storage account") with { Help = "Unique in Azure: 3 to 24 lowercase letters and digits." },
                Named("schemaRegistry", "Schema registry"), Named("namespace", "Device Registry namespace"),
            ],
            RunAsync = CreateRegistryAsync,
        };
        yield return new()
        {
            Id = "edge.init", Group = Aio, Title = "8. Prepare the cluster for IoT Operations",
            Description = "Installs the base extensions on the Arc cluster (az iot ops init).",
            Confirmation = "It installs extensions on the cluster.",
            Parameters = [Distro(), Group(), Cluster()],
            RunAsync = async (c, ct) =>
            {
                await ReadyForAioAsync(c, ct);
                await az.RunAsync(["extension", "add", "--upgrade", "--name", "azure-iot-ops", "--yes"], c.Log, ct);
                // --health-checks-max 0: Resource Health stays 'Unavailable' long after the cluster is back; connectivity is checked above.
                await WithProgressAsync(c, ["iot", "ops", "init", "--subscription", c.SubscriptionId, "-g", c["edge.resourceGroup"], "--cluster", c["edge.cluster"], "--no-progress", "--health-checks-max", "0"], ct);
                return "The cluster is prepared.";
            },
        };
        yield return new()
        {
            Id = "edge.create", Group = Aio, Title = "9. Create the instance",
            Description = "Creates the IoT Operations instance with a small broker, on the chosen Device Registry namespace (az iot ops create).",
            Confirmation = "It deploys Azure IoT Operations: it takes a long time and uses much of the machine.",
            Parameters =
            [
                Distro(), Group(), Cluster(), Instance(), Named("customLocation", "Custom location"),
                Named("schemaRegistry", "Schema registry") with { Suggest = (c, ct) => NamesAsync(Registry(c, "schemaRegistries", ct)) },
                Named("namespace", "Device Registry namespace") with { Suggest = (c, ct) => NamesAsync(Registry(c, "namespaces", ct)) },
            ],
            RunAsync = async (c, ct) =>
            {
                var registry = await FindAsync(c, "schemaRegistries", c["edge.schemaRegistry"], ct);
                var ns = await FindAsync(c, "namespaces", c["edge.namespace"], ct);
                await ReadyForAioAsync(c, ct);
                await ClearStaleBindingAsync(c, ct);
                await WithProgressAsync(c,
                [
                    "iot", "ops", "create", "--subscription", c.SubscriptionId, "-g", c["edge.resourceGroup"], "--cluster", c["edge.cluster"],
                    "--custom-location", c["edge.customLocation"], "-n", c["edge.instance"], "--sr-resource-id", registry, "--ns-resource-id", ns,
                    "--broker-frontend-replicas", "1", "--broker-frontend-workers", "1", "--broker-backend-part", "1", "--broker-backend-workers", "1",
                    "--broker-backend-rf", "2", "--broker-mem-profile", "Low", "--feature", "opcua.mode=Stable", "--no-progress", "--health-checks-max", "0",
                ], ct);
                return $"Instance {c["edge.instance"]} created.";
            },
        };
        yield return new()
        {
            Id = "edge.secretsync", Group = Aio, Title = "10. Secret sync",
            Description = "Synchronises the Key Vault to the cluster with the secret sync identity (az iot ops secretsync enable).",
            Parameters = [Group(), Instance(), Named("keyVault", "Key Vault"), Named("secretsIdentity", "Secret sync identity")],
            RunAsync = async (c, ct) =>
            {
                await az.RunAsync(["iot", "ops", "secretsync", "enable", "--subscription", c.SubscriptionId, "-g", c["edge.resourceGroup"], "-n", c["edge.instance"],
                    "--kv-resource-id", IdOf(c, "Microsoft.KeyVault", "vaults", c["edge.keyVault"]),
                    "--mi-user-assigned", IdOf(c, "Microsoft.ManagedIdentity", "userAssignedIdentities", c["edge.secretsIdentity"])], c.Log, ct);
                return "Secret sync enabled.";
            },
        };
        yield return new()
        {
            Id = "edge.identity", Group = Aio, Title = "11. Instance identity",
            Description = "Assigns the identity of the instance (az iot ops identity assign).",
            Parameters = [Group(), Instance(), Named("opsIdentity", "Instance identity")],
            RunAsync = async (c, ct) =>
            {
                await az.RunAsync(["iot", "ops", "identity", "assign", "--subscription", c.SubscriptionId, "-g", c["edge.resourceGroup"], "-n", c["edge.instance"],
                    "--mi-user-assigned", IdOf(c, "Microsoft.ManagedIdentity", "userAssignedIdentities", c["edge.opsIdentity"])], c.Log, ct);
                return "Identity assigned.";
            },
        };
    }

    /// <summary>What <c>az iot ops schema registry create</c> does, over REST. Every part is kept when it already exists.</summary>
    private async Task<string> CreateRegistryAsync(OperationContext c, CancellationToken ct)
    {
        var account = c["edge.storageAccount"];
        if (account.Length is < 3 or > 24 || !account.All(ch => char.IsAsciiDigit(ch) || char.IsAsciiLetterLower(ch)))
            throw new ArgumentException($"'{account}' is not a storage account name: 3 to 24 lowercase letters and digits.");
        var accountId = IdOf(c, "Microsoft.Storage", "storageAccounts", account);
        var registryId = IdOf(c, "Microsoft.DeviceRegistry", "schemaRegistries", c["edge.schemaRegistry"]);

        // Looked at first: a registry on another account must stop the operation before anything is created.
        var registry = await c.Arm.GetOrNullAsync(registryId, SchemaRegistryApi, ct);
        if (registry?["properties"]?["storageAccountContainerUrl"]?.GetValue<string>() is { } used
            && !used.StartsWith($"https://{account}.", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"The schema registry {c["edge.schemaRegistry"]} already uses another storage: {used}");

        var storage = await c.Arm.GetOrNullAsync(accountId, StorageApi, ct);
        if (storage is null)
        {
            await c.Arm.PutAsync(accountId, StorageApi, new JsonObject
            {
                ["location"] = c["edge.location"],
                ["kind"] = "StorageV2",
                ["sku"] = new JsonObject { ["name"] = "Standard_LRS" },
                ["properties"] = new JsonObject { ["isHnsEnabled"] = true, ["allowBlobPublicAccess"] = false, ["minimumTlsVersion"] = "TLS1_2" },
            }, ct);
            storage = await c.Arm.GetAsync(accountId, StorageApi, ct);
        }

        if (storage!["properties"]?["isHnsEnabled"]?.GetValue<bool>() != true)
            throw new InvalidOperationException($"The storage account {account} has no hierarchical namespace, which the schema registry requires.");

        var container = $"{accountId}/blobServices/default/containers/{SchemaContainer}";
        if (await c.Arm.GetOrNullAsync(container, StorageApi, ct) is null)
            await c.Arm.PutAsync(container, StorageApi, new JsonObject(), ct);

        if (registry is null)
        {
            var url = storage["properties"]!["primaryEndpoints"]!["blob"]!.GetValue<string>().TrimEnd('/') + "/" + SchemaContainer;
            await c.Arm.PutAsync(registryId, SchemaRegistryApi, new JsonObject
            {
                ["location"] = c["edge.location"],
                ["identity"] = new JsonObject { ["type"] = "SystemAssigned" },
                ["properties"] = new JsonObject { ["namespace"] = c["edge.schemaRegistry"], ["storageAccountContainerUrl"] = url },
            }, ct);
            registry = await c.Arm.GetAsync(registryId, SchemaRegistryApi, ct);
        }

        var principal = registry!["identity"]?["principalId"]?.GetValue<string>()
                        ?? throw new InvalidOperationException($"The schema registry {c["edge.schemaRegistry"]} has no system identity.");
        await new RoleAssignments(c.Arm, c.SubscriptionId).EnsureAsync(container, StorageBlobDataContributor, principal, "ServicePrincipal", ct);

        await new Adr(c.Arm, c.SubscriptionId, c["edge.resourceGroup"], Segment(c["edge.namespace"])).EnsureNamespaceAsync(c["edge.location"], ct);
        return $"Schema registry {c["edge.schemaRegistry"]} and namespace {c["edge.namespace"]} are ready.";
    }

    private static async Task<JsonNode> IdentityAsync(OperationContext c, string name, CancellationToken ct)
    {
        var path = IdOf(c, "Microsoft.ManagedIdentity", "userAssignedIdentities", name);
        return await c.Arm.GetOrNullAsync(path, IdentityApi, ct)
               ?? (await c.Arm.PutAsync(path, IdentityApi, new JsonObject { ["location"] = c["edge.location"] }, ct))!;
    }

    /// <summary>az crashes on a cluster that is not connected: check, start the keep-alive task and wait.</summary>
    private async Task ReadyForAioAsync(OperationContext c, CancellationToken ct)
    {
        var arc = await ArcAsync(c, ct) ?? throw new InvalidOperationException($"{c["edge.cluster"]} is not connected to Arc: run 'Connect the cluster' first.");
        await CheckRegionAsync(c, arc["location"]!.GetValue<string>(), ct);
        if (Connected(arc))
            return;
        c.Log("The cluster is offline: starting the keep-alive task.");
        await wsl.StartKeepAliveAsync(c["edge.distro"], c.Log, ct);
        // Azure shows the state some minutes after the agents connect.
        for (var attempt = 0; attempt < 30; attempt++)
        {
            await delay(TimeSpan.FromSeconds(20), ct);
            if (await ArcAsync(c, ct) is { } now && Connected(now))
                return;
            c.Log("Waiting for Arc to see the cluster.");
        }

        throw new TimeoutException($"Arc does not see {c["edge.cluster"]}: check that {c["edge.distro"]} is on and the pods of 'azure-arc' run.");

        static bool Connected(JsonNode connected) => connected["properties"]?["connectivityStatus"]?.GetValue<string>() == "Connected";
    }

    /// <summary>A namespace still bound to a custom location that no longer exists makes the deployment fail.</summary>
    private async Task ClearStaleBindingAsync(OperationContext c, CancellationToken ct)
    {
        var k = Kube(c);
        if (await k.NamespaceAnnotationAsync(AioNamespace, "customLocationId", ct) is not { Length: > 0 } bound)
            return;
        if (await c.Arm.GetOrNullAsync(bound, CustomLocationApi, ct) is not null)
        {
            c.Log($"The namespace {AioNamespace} belongs to an existing custom location: left as it is.");
            return;
        }

        c.Log($"The namespace {AioNamespace} is bound to a custom location that does not exist: removing the binding.");
        await k.RemoveNamespaceAnnotationsAsync(AioNamespace, ["customLocationId", "customLocationTenantId", "hostType"], ct);
    }

    /// <summary>Runs a long az command and, meanwhile, reports the pods of the cluster.</summary>
    private async Task WithProgressAsync(OperationContext c, string[] arguments, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var progress = ReportAsync(stop.Token);
        try
        {
            await az.RunAsync(arguments, c.Log, ct);
        }
        finally
        {
            await stop.CancelAsync();
            await progress;
        }

        async Task ReportAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), token);
                    c.Log(await Kube(c).PodSummaryAsync(token));
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    // Only information: it must not stop the deployment.
                    c.Log("Cluster not readable: " + ex.Message);
                }
            }
        }
    }

    // ---- devices ---------------------------------------------------------------------------------------------------

    private static IEnumerable<HarnessOperation> ManageDevices()
    {
        yield return new()
        {
            Id = "edge.device-list", Group = Devices, Title = "List devices",
            Description = "The devices of the namespace of the instance.",
            Parameters = [Group(), Instance()],
            RunAsync = async (c, ct) =>
            {
                var (ns, _) = await InstanceAsync(c, ct);
                var count = 0;
                await foreach (var d in c.Arm.ListAsync(ns + "/devices", DeviceRegistryApi, ct))
                {
                    c.Log($"{d["name"]}  enabled={d["properties"]?["enabled"]}");
                    count++;
                }

                return $"{count} devices.";
            },
        };
        yield return DeviceOperation("edge.device-create", "Create device", "Creates the device on the instance.", null,
            [Named("manufacturer", "Manufacturer") with { Required = false }, Named("model", "Model") with { Required = false }],
            async (c, path, ct) =>
            {
                var (ns, location) = await InstanceAsync(c, ct);
                // A creation the cluster refused leaves the resource behind in 'Failed': write it again.
                if (await c.Arm.GetOrNullAsync(path, DeviceRegistryApi, ct) is { } old && old["properties"]?["provisioningState"]?.GetValue<string>() != "Failed")
                    return "It already exists.";
                var region = (await c.Arm.GetAsync(ns, DeviceRegistryApi, ct))!["location"]!.GetValue<string>();
                var properties = new JsonObject { ["enabled"] = true };
                if (c.Optional("edge.manufacturer") is { } manufacturer)
                    properties["manufacturer"] = manufacturer;
                if (c.Optional("edge.model") is { } model)
                    properties["model"] = model;
                await c.Arm.PutAsync(path, DeviceRegistryApi, new JsonObject { ["location"] = region, ["extendedLocation"] = location, ["properties"] = properties }, ct);
                return "Device created.";
            });
        yield return DeviceOperation("edge.device-show", "Show device", "The device and its endpoints.", null, [],
            async (c, path, ct) =>
            {
                var device = await c.Arm.GetAsync(path, DeviceRegistryApi, ct);
                c.Log(device!["properties"]!.ToJsonString());
                return "Read.";
            });
        yield return DeviceOperation("edge.device-endpoint", "Add OPC UA endpoint", "Adds an inbound endpoint with anonymous authentication.", null,
            [
                Named("endpoint", "Endpoint name"), Named("address", "OPC UA address") with { Help = "For example opc.tcp://opcplc:50000" },
                Named("endpointType", "Endpoint type") with { Default = "Microsoft.OpcUa" },
            ],
            async (c, path, ct) =>
            {
                var inbound = new JsonObject
                {
                    [c["edge.endpoint"]] = new JsonObject
                    {
                        ["address"] = c["edge.address"], ["endpointType"] = c["edge.endpointType"],
                        ["authentication"] = new JsonObject { ["method"] = "Anonymous" },
                    },
                };
                await c.Arm.PatchAsync(path, DeviceRegistryApi, new JsonObject { ["properties"] = new JsonObject { ["endpoints"] = new JsonObject { ["inbound"] = inbound } } }, ct);
                return $"Endpoint {c["edge.endpoint"]} added.";
            });
        yield return Enablement("edge.device-enable", "Enable device", true);
        yield return Enablement("edge.device-disable", "Disable device", false);
        yield return DeviceOperation("edge.device-delete", "Delete device", "Deletes the device.", "The device is deleted and cannot be recovered.", [],
            async (c, path, ct) => await c.Arm.DeleteAsync(path, DeviceRegistryApi, ct) ? "Deleted." : "It did not exist.");
    }

    private static HarnessOperation Enablement(string id, string title, bool enabled) =>
        DeviceOperation(id, title, "Keeps configuration and endpoints.", null, [], async (c, path, ct) =>
        {
            await c.Arm.PatchAsync(path, DeviceRegistryApi, new JsonObject { ["properties"] = new JsonObject { ["enabled"] = enabled } }, ct);
            return enabled ? "Enabled." : "Disabled.";
        });

    private static HarnessOperation DeviceOperation(string id, string title, string description, string? confirmation, OperationParameter[] more,
        Func<OperationContext, string, CancellationToken, Task<string>> run) => new()
    {
        Id = id, Group = Devices, Title = title, Description = description, Confirmation = confirmation,
        Parameters = [Group(), Instance(), Named("device", "Device name"), .. more],
        RunAsync = async (c, ct) => await run(c, (await InstanceAsync(c, ct)).Namespace + "/devices/" + Segment(c["edge.device"]), ct),
    };

    /// <summary>The Device Registry namespace of the instance and its custom location.</summary>
    private static async Task<(string Namespace, JsonNode Location)> InstanceAsync(OperationContext c, CancellationToken ct)
    {
        var instance = await c.Arm.GetOrNullAsync(IdOf(c, "Microsoft.IoTOperations", "instances", c["edge.instance"]), InstanceApi, ct)
                       ?? throw new InvalidOperationException($"No instance {c["edge.instance"]} in {c["edge.resourceGroup"]}.");
        var ns = instance["properties"]?["adrNamespaceRef"]?["resourceId"]?.GetValue<string>()
                 ?? throw new InvalidOperationException("The instance has no Device Registry namespace.");
        return (ns, instance["extendedLocation"]!.DeepClone());
    }

    // ---- removal ---------------------------------------------------------------------------------------------------

    private IEnumerable<HarnessOperation> Remove()
    {
        yield return new()
        {
            Id = "edge.delete-instance", Group = Removal, Title = "Delete the IoT Operations instance",
            Description = "Removes the instance (az iot ops delete).", Confirmation = "The instance is deleted with its configuration.",
            Parameters = [Group(), Instance()],
            RunAsync = async (c, ct) =>
            {
                await az.RunAsync(["iot", "ops", "delete", "--subscription", c.SubscriptionId, "-g", c["edge.resourceGroup"], "-n", c["edge.instance"], "--yes", "--no-progress"], c.Log, ct);
                return "Instance deleted.";
            },
        };
        yield return new()
        {
            Id = "edge.delete-arc", Group = Removal, Title = "Disconnect the cluster from Arc",
            Description = "Removes the agents and the Azure resource (az connectedk8s delete).", Confirmation = "The Arc agents leave the cluster and the connected cluster is deleted.",
            Parameters = [Distro(), Group(), Cluster()],
            RunAsync = async (c, ct) =>
            {
                Kube(c);
                await az.RunAsync(["connectedk8s", "delete", "--subscription", c.SubscriptionId, "--resource-group", c["edge.resourceGroup"], "--name", c["edge.cluster"],
                    "--kube-config", Kubeconfig(c["edge.distro"]), "--yes"], c.Log, ct);
                return "Disconnected.";
            },
        };
        yield return new()
        {
            Id = "edge.delete-k3s", Group = Removal, Title = "Uninstall k3s",
            Description = "Removes the scheduled task, k3s and the kubeconfig. The distribution stays.",
            Confirmation = "k3s and everything running in it are removed.",
            Parameters = [Distro()],
            RunAsync = async (c, ct) =>
            {
                var distro = Wsl.Distro(c["edge.distro"]);
                var removed = await wsl.RemoveKeepAliveAsync(distro, c.Log, ct);
                await wsl.ScriptAsync(distro, "if [ -x /usr/local/bin/k3s-uninstall.sh ]; then /usr/local/bin/k3s-uninstall.sh; else echo 'k3s is not installed.'; fi", c.Log, ct, asRoot: true);
                // Delete throws when the folder itself is missing.
                if (File.Exists(Kubeconfig(distro)))
                    File.Delete(Kubeconfig(distro));
                return removed ? "k3s, its task and its kubeconfig are removed." : "k3s and its kubeconfig are removed (there was no task).";
            },
        };
    }

    // ---- shared ----------------------------------------------------------------------------------------------------

    private static string Segment(string name) =>
        name.AsSpan().IndexOfAny("/\\?#") < 0 ? name : throw new ArgumentException($"'{name}' is not a resource name.");

    private static string IdOf(OperationContext c, string provider, string type, string name) =>
        ResourceId.Create(c.SubscriptionId, c["edge.resourceGroup"], provider, type, Segment(name)).ToString();

    private static IAsyncEnumerable<JsonNode> Registry(OperationContext c, string type, CancellationToken ct) =>
        c.Arm.ListAsync($"/subscriptions/{c.SubscriptionId}/providers/Microsoft.DeviceRegistry/{type}", DeviceRegistryApi, ct);

    private static async Task<string> FindAsync(OperationContext c, string type, string name, CancellationToken ct)
    {
        await foreach (var item in Registry(c, type, ct))
        {
            if (string.Equals(item["name"]?.GetValue<string>(), name, StringComparison.OrdinalIgnoreCase))
                return item["id"]!.GetValue<string>();
        }

        throw new InvalidOperationException($"No {type} named '{name}' in the subscription.");
    }

    private static async Task<IReadOnlyList<string>> NamesAsync(IAsyncEnumerable<JsonNode> items)
    {
        var names = new List<string>();
        await foreach (var item in items)
            names.Add(item["name"]!.GetValue<string>());
        names.Sort(StringComparer.OrdinalIgnoreCase);
        return names;
    }
}
