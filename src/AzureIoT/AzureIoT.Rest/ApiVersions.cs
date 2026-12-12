namespace AzureIoT.Rest;

/// <summary>
/// The api-version of every area, in one place. Preview versions change: each value says where it comes from.
/// </summary>
public static class ApiVersions
{
    /// <summary>Resource groups (<c>Microsoft.Resources</c>). Standard ARM.</summary>
    public const string ResourceGroups = "2021-04-01";

    /// <summary>Role assignments (<c>Microsoft.Authorization</c>). Standard ARM.</summary>
    public const string RoleAssignments = "2022-04-01";

    /// <summary>Event Grid namespaces and MQTT clients (<c>Microsoft.EventGrid</c>).</summary>
    public const string EventGrid = "2025-02-15";

    /// <summary>Resource providers (<c>Microsoft.Resources</c>). Standard ARM.</summary>
    public const string Providers = "2021-04-01";

    /// <summary>IoT Hub ARM resource (<c>Microsoft.Devices/IotHubs</c>). Standard ARM.</summary>
    public const string IotHubs = "2023-06-30";

    /// <summary>DPS ARM resource (<c>Microsoft.Devices/provisioningServices</c>). Read live 2026-12-12 (see the live notes).</summary>
    public const string ProvisioningServices = "2025-02-01-preview";

    /// <summary>DPS CA certificates (ARM).</summary>
    public const string DpsCertificates = "2022-12-12";

    /// <summary>DPS service API (enrollment groups, data plane). Preview: the ADR issuer fields need it (read live 2026-12-12).</summary>
    public const string DpsService = "2026-11-02-preview";

    /// <summary>IoT Hub service data plane (identities, twins).</summary>
    public const string HubService = "2021-04-12";

    /// <summary>ADR namespaces and registry devices. Used live by WPC and Forge.</summary>
    public const string Adr = "2026-11-01";

    /// <summary>
    /// ADR authentication profiles, groups, jobs, certificate authorities. Live answer on 2026-12-12:
    /// "supported api-versions are '2026-11-02-preview'" for these types, not <see cref="Adr"/>.
    /// </summary>
    public const string AdrPreview = "2026-11-02-preview";
}
