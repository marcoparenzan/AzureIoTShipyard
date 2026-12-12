namespace AzureIoT.Rest;

/// <summary>Built-in role definitions used by Azure IoT (assign them with <c>DotNetAzureHarness.Rest.RoleAssignments</c>).</summary>
public static class IotRoles
{
    /// <summary>IoT Hub Data Contributor.</summary>
    public const string IotHubDataContributor = "4fc6c259-987e-4a07-842e-c321cc9d413f";

    /// <summary>Device Provisioning Service Data Contributor.</summary>
    public const string DpsDataContributor = "dfce44e4-17b7-4bd1-a6d1-04996ec95633";

    /// <summary>Azure Device Registry Administrator.</summary>
    public const string AdrAdministrator = "12675fd7-7f59-493f-9201-f7944860a2f1";
}
