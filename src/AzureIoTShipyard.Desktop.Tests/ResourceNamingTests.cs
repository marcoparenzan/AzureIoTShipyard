using AzureIoTShipyard.Desktop.Core;
using Xunit;

namespace AzureIoTShipyard.Desktop.Tests;

public sealed class ResourceNamingTests
{
    private static NamingContext Ctx(string project = "Demo Hub", string region = "uksouth", string sub = "00000000-0000-0000-0000-000000000001", string index = "", string env = "dev", string? module = null)
        => new(project, region, sub, index, env, module);

    [Fact]
    public void ComposesProjectModuleEnvironmentAndRegionInLowercaseWithoutSeparators()
    {
        Assert.Equal("demohubrcadevuks", ResourceNaming.Suggest("p", "rootCaName", Ctx()));
        Assert.Equal("demohubrcadev", ResourceNaming.Suggest("p", "rootCaName", Ctx(region: "")));
        Assert.Equal("demohubicadevuks", ResourceNaming.Suggest("p", "issuingCaName", Ctx()));
        Assert.Equal("demohubcpdevuks", ResourceNaming.Suggest("p", "policyName", Ctx()));
        // Environment is optional too.
        Assert.Equal("demohubrcauks", ResourceNaming.Suggest("p", "rootCaName", Ctx(env: "")));
    }

    [Fact]
    public void TheModuleIsOnByDefaultForEveryNameExceptResourceGroupsAndCanBeTurnedOff()
    {
        // The module is on by default: <project><module><env><region>.
        Assert.Equal("demohubadrdevuks", ResourceNaming.Suggest("p", "namespaceName", Ctx()));
        // The user can turn it off (empty) or change it...
        Assert.Equal("demohubdevuks", ResourceNaming.Suggest("p", "namespaceName", Ctx(module: "")));
        // ...but never on a resource group: whatever is typed, its name carries no module.
        Assert.Equal("demohubdevuks", ResourceNaming.Suggest("azure-iot-adr", "resourceGroup", Ctx()));
        Assert.Equal("demohubdevuks", ResourceNaming.Suggest("azure-iot-adr", "resourceGroup", Ctx(module: "adr")));
        // Anything typed as module is normalized like the other tokens.
        Assert.Equal("demohubedgedevuks", ResourceNaming.Suggest("p", "namespaceName", Ctx(module: "Edge!")));
    }

    [Fact]
    public void RegionWithSpacesIsNormalizedAndIndexAllowsMoreInstancesOfTheSameRole()
    {
        Assert.Equal("demohubadrdevuks01", ResourceNaming.Suggest("p", "namespaceName", Ctx(region: "UK South", index: "01")));
        Assert.NotEqual(ResourceNaming.Suggest("p", "namespaceName", Ctx(index: "01")), ResourceNaming.Suggest("p", "namespaceName", Ctx(index: "02")));
    }

    [Fact]
    public void ProcedureSpecificRulesWinOverGenericOnes()
    {
        // A resource group never carries the suffix of the resources it holds.
        foreach (var procedure in new[] { "azure-iot-adr", "azure-iot-hub", "azure-aio" }) Assert.Equal("demohubdevuks", ResourceNaming.Suggest(procedure, "resourceGroup", Ctx()));
        foreach (var parameter in new[] { "adrResourceGroup", "networkResourceGroup", "computeResourceGroup" }) Assert.Equal("demohubdevuks", ResourceNaming.Suggest("p", parameter, Ctx()));
        Assert.Null(ResourceNaming.Suggest("azure-iot-hub-device", "resourceGroup", Ctx())); // an existing hub's RG is selected, not composed
    }

    [Fact]
    public void EnvironmentAndRegionAreOnByDefaultAndTheHashIsOffAndEachCanBeSwitched()
    {
        Assert.Equal("demohubhubdevuks", ResourceNaming.Suggest("p", "hubName", Ctx())); // default: env and region on, hash off
        Assert.Equal("demohubhubuks", ResourceNaming.Suggest("p", "hubName", Ctx() with { UseEnvironment = false }));
        Assert.Equal("demohubhubdev", ResourceNaming.Suggest("p", "hubName", Ctx() with { UseRegion = false }));
        Assert.Equal("demohubhub", ResourceNaming.Suggest("p", "hubName", Ctx() with { UseEnvironment = false, UseRegion = false }));
        var withHash = ResourceNaming.Suggest("p", "hubName", Ctx() with { UseHash = true })!;
        Assert.Matches("^demohubhubdevuks[0-9a-f]{4}$", withHash);
        // Stable: same subscription, same hash; another subscription, another hash.
        Assert.Equal(withHash, ResourceNaming.Suggest("p", "hubName", Ctx() with { UseHash = true }));
        Assert.NotEqual(withHash, ResourceNaming.Suggest("p", "hubName", Ctx(sub: "00000000-0000-0000-0000-000000000002") with { UseHash = true }));
        // The hash applies to any name, resource groups included.
        Assert.Matches("^demohubdevuks[0-9a-f]{4}$", ResourceNaming.Suggest("azure-iot-adr", "resourceGroup", Ctx() with { UseHash = true }));
    }

    [Fact]
    public void GloballyUniqueTypesGetNoHashAndTheSameInputsGiveTheSameName()
    {
        // No hash is appended any more: the user edits the name if Azure reports it as taken.
        var a = ResourceNaming.Suggest("p", "hubName", Ctx())!;
        Assert.Equal("demohubhubdevuks", a);
        Assert.Equal(a, ResourceNaming.Suggest("p", "hubName", Ctx(sub: "00000000-0000-0000-0000-000000000002")));
        Assert.Null(ResourceNaming.Validate("p", "hubName", a));
        Assert.Equal("demohubdpsdevuks", ResourceNaming.Suggest("p", "dpsName", Ctx()));
    }

    [Fact]
    public void CompactTypesHaveNoHyphensAndRespectTheirMaximumLength()
    {
        var storage = ResourceNaming.Suggest("p", "storageAccount", Ctx(project: "A very long project name for storage", region: "westeurope"))!;
        Assert.InRange(storage.Length, 3, 24);
        Assert.Matches("^[a-z0-9]+$", storage);
        Assert.Null(ResourceNaming.Validate("p", "storageAccount", storage));
    }

    [Fact]
    public void KeyVaultStartsWithALetterAndFitsTwentyFourCharacters()
    {
        var vault = ResourceNaming.Suggest("p", "keyVault", Ctx(project: "2026-demo-project-name", region: "westeurope"))!;
        Assert.True(char.IsAsciiLetter(vault[0]));
        Assert.True(vault.Length <= 24);
        Assert.Null(ResourceNaming.Validate("p", "keyVault", vault));
    }

    [Fact]
    public void LongProjectNamesAreTruncatedButModuleEnvironmentAndRegionSurvive()
    {
        var hub = ResourceNaming.Suggest("p", "hubName", Ctx(project: new string('x', 80)))!;
        Assert.True(hub.Length <= 50);
        Assert.EndsWith("hubdevuks", hub);
    }

    [Fact]
    public void NetworkAndVmNamesFollowTheSameConventionAndTheWindowsComputerNameFitsFifteenCharacters()
    {
        Assert.Equal("demohubvnetdevuks", ResourceNaming.Suggest("azure-network-foundation", "vnetName", Ctx()));
        Assert.Equal("demohubvpngwdevuks", ResourceNaming.Suggest("azure-network-foundation", "vpnGatewayName", Ctx()));
        // The module is on by default for every name, so two public IPs of the same project never collide.
        Assert.Equal("demohubbastionpipdevuks", ResourceNaming.Suggest("azure-network-foundation", "bastionPublicIpName", Ctx()));
        Assert.Equal("demohubvpnpipdevuks", ResourceNaming.Suggest("azure-network-foundation", "vpnPublicIpName", Ctx()));

        // The VM resource name is complete; the computer name is its short form (Windows: at most 15 characters), shortened only when needed.
        Assert.Equal("thethingshubvmdevuks", ResourceNaming.Suggest("azure-vm", "vmName", Ctx(project: "thethingshub")));
        var vm = ResourceNaming.Suggest("azure-vm", "computerName", Ctx(project: "thethingshub"))!;
        Assert.True(vm.Length <= 15, vm);
        Assert.Equal("thethingshvmdev", vm); // with the "vm" module on by default the region is the first to give way (see Compose)
        Assert.Null(ResourceNaming.Validate("azure-vm", "computerName", vm));
        Assert.NotNull(ResourceNaming.Validate("azure-vm", "computerName", "thethingshubdevuks"));
        Assert.Null(ResourceNaming.Validate("azure-vm", "vmName", "thethingshubdevuks"));
        // Short names that fit are the same as the complete one.
        Assert.Equal(ResourceNaming.Suggest("azure-vm", "vmName", Ctx(project: "demo")), ResourceNaming.Suggest("azure-vm", "computerName", Ctx(project: "demo")));
    }

    [Fact]
    public void EveryVNetAndEveryVmHasItsCodeInTheResourceGroupAndInItsResources()
    {
        static NamingContext Coded(string code) => new("thing26", "uksouth", "", "", "dev", Code: code);
        // The VNet code is in the VNet resource group and in the network resources (with their role); the group never carries a role.
        Assert.Equal("thing26hubdevuks", ResourceNaming.Suggest("azure-network-foundation", "networkResourceGroup", Coded("hub")));
        Assert.Equal("thing26hubvnetdevuks", ResourceNaming.Suggest("azure-network-foundation", "vnetName", Coded("hub")));
        Assert.Equal("thing26hubbastiondevuks", ResourceNaming.Suggest("azure-network-foundation", "bastionName", Coded("hub")));
        // The VM code is in the VM group, the VM and its NIC: the VM is identified by the code (no role suffix); the computer name is the short form.
        Assert.Equal("thing26web01devuks", ResourceNaming.Suggest("azure-vm", "vmName", Coded("web01")));
        Assert.Equal("thing26web01dev", ResourceNaming.Suggest("azure-vm", "computerName", Coded("web01")));
        // The reported case: 18 characters do not fit, the project gives way (the user corrects it by hand).
        Assert.Equal("thing26devicesdevuks", ResourceNaming.Suggest("azure-vm", "vmName", Coded("devices")));
        Assert.Equal("thingdevicesdev", ResourceNaming.Suggest("azure-vm", "computerName", Coded("devices")));
        Assert.Equal("thing26web01devuks", ResourceNaming.Suggest("azure-vm", "computeResourceGroup", Coded("web01")));
        Assert.Equal("thing26web01nicdevuks", ResourceNaming.Suggest("azure-vm", "nicName", Coded("web01")));
        Assert.Equal("thing26web01pipdevuks", ResourceNaming.Suggest("azure-vm", "publicIpName", Coded("web01")));
        Assert.Equal("thing26vnetdevuks", ResourceNaming.Suggest("azure-network-foundation", "vnetName", Coded("vnet"))); // the default code equals the role
        // The dedicated AIO resource group: Kubernetes and AIO propose the same name from the same code.
        Assert.Equal("thing26aiodevuks", ResourceNaming.Suggest("azure-kubernetes", "resourceGroup", Coded("aio")));
        Assert.Equal("thing26aiodevuks", ResourceNaming.Suggest("azure-aio", "resourceGroup", Coded("aio")));
        // Inside the default VNet the VPN and Bastion names carry no code; another code is kept.
        Assert.Equal("thing26vpnpipdevuks", ResourceNaming.Suggest("azure-network-foundation", "vpnPublicIpName", Coded("vnet")));
        Assert.Equal("thing26vnetdevuks", ResourceNaming.Suggest("azure-network-foundation", "networkResourceGroup", Coded("vnet")));
        Assert.Equal("thing26hubvpnpipdevuks", ResourceNaming.Suggest("azure-network-foundation", "vpnPublicIpName", Coded("hub")));
        // The code only counts where the rule names it: a hub is not affected, and without a code the names are the usual ones.
        Assert.Equal("thing26hubdevuks", ResourceNaming.Suggest("p", "hubName", Coded("web01")));
        Assert.Equal("thing26devuks", ResourceNaming.Suggest("azure-vm", "computeResourceGroup", Coded("")));
        Assert.Equal("thing26vmdevuks", ResourceNaming.Suggest("azure-vm", "vmName", Coded("")));
    }

    [Fact]
    public void EffectiveModuleTellsWhichModuleTheNameUses()
    {
        var rule = ResourceNaming.RuleFor("p", "rootCaName")!;
        Assert.Equal("rca", ResourceNaming.EffectiveModule(rule, Ctx()));
        Assert.Equal("", ResourceNaming.EffectiveModule(rule, Ctx(module: "")));
        Assert.Equal("adr", ResourceNaming.EffectiveModule(ResourceNaming.RuleFor("p", "namespaceName")!, Ctx())); // on for every name
        Assert.Equal("", ResourceNaming.EffectiveModule(ResourceNaming.RuleFor("azure-iot-adr", "resourceGroup")!, Ctx())); // resource groups carry no role
    }

    [Fact]
    public void RegionsAreAbbreviatedToThreeCharactersAndEveryKnownCodeIsUnique()
    {
        Assert.Equal("uks", ResourceNaming.RegionCode("uksouth"));
        Assert.Equal("uks", ResourceNaming.RegionCode("UK South"));
        Assert.Equal("weu", ResourceNaming.RegionCode("westeurope"));
        Assert.Equal("", ResourceNaming.RegionCode(""));
        Assert.Equal("uks", ResourceNaming.RegionCode("uks")); // already a code
        Assert.Equal("fut", ResourceNaming.RegionCode("futureregion")); // unknown: first three letters
        var regions = new[] { "westeurope", "northeurope", "uksouth", "ukwest", "francecentral", "germanywestcentral", "switzerlandnorth", "swedencentral", "norwayeast", "polandcentral", "italynorth", "spaincentral", "eastus", "eastus2", "centralus", "northcentralus", "southcentralus", "westcentralus", "westus", "westus2", "westus3", "canadacentral", "canadaeast", "brazilsouth", "mexicocentral", "eastasia", "southeastasia", "japaneast", "japanwest", "koreacentral", "australiaeast", "australiasoutheast", "newzealandnorth", "centralindia", "southindia", "uaenorth", "qatarcentral", "israelcentral", "southafricanorth" };
        var codes = regions.Select(ResourceNaming.RegionCode).ToList();
        Assert.All(codes, c => Assert.Equal(3, c.Length));
        Assert.Equal(codes.Count, codes.Distinct().Count());
    }

    [Fact]
    public void NoSuggestionWithoutRuleOrProjectName()
    {
        Assert.Null(ResourceNaming.Suggest("p", "deviceId", Ctx()));
        Assert.Null(ResourceNaming.Suggest("p", "hubName", Ctx(project: "  ")));
    }

    [Theory]
    [InlineData("hubName", "ab", true)]
    [InlineData("hubName", "Demo_Hub", true)]
    [InlineData("hubName", "demo-hub-", true)]
    [InlineData("hubName", "demo-hub", false)]
    [InlineData("storageAccount", "demo-store", true)]
    [InlineData("keyVault", "1vault", true)]
    public void ValidateReportsAzureConstraintViolations(string parameter, string name, bool invalid)
        => Assert.Equal(invalid, ResourceNaming.Validate("p", parameter, name) is not null);

    [Fact]
    public void EveryRuleProducesAValidNameForTypicalInputs()
    {
        foreach (var parameter in new[] { "hubName", "dpsName", "namespaceName", "rootCaName", "issuingCaName", "policyName", "enrollmentId", "dpsLinkName", "hubLinkName",
            "clusterName", "storageAccount", "keyVault", "secretsIdentity", "opsIdentity", "schemaRegistry", "customLocation", "instanceName", "adrResourceGroup" })
        {
            var name = ResourceNaming.Suggest("p", parameter, Ctx(project: "thethingshub", region: "westeurope"));
            Assert.NotNull(name);
            Assert.Null(ResourceNaming.Validate("p", parameter, name!));
        }
    }
}
