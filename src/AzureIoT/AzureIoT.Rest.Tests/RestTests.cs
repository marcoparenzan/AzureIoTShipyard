using System.Net;
using System.Text.Json.Nodes;

namespace AzureIoT.Rest.Tests;

public class RestTests
{
    [Fact]
    public async Task Resource_group_ensure_creates_only_when_missing()
    {
        var (arm, h) = Make.Arm();
        h.Enqueue(HttpStatusCode.NotFound, "{}").Enqueue(HttpStatusCode.Created, """{"name":"rg","properties":{"provisioningState":"Succeeded"}}""");
        var rg = new ResourceGroups(arm, Make.Sub);
        var created = await rg.EnsureAsync("rg", "uksouth", new Dictionary<string, string> { ["env"] = "dev" });
        Assert.Equal("rg", created["name"]!.GetValue<string>());
        Assert.Equal(HttpMethod.Put, h.Requests[1].Method);
        Assert.Contains("/resourceGroups/rg?api-version=2021-04-01", h.Requests[1].Uri.ToString());
        var body = JsonNode.Parse(h.Requests[1].Body!)!;
        Assert.Equal("uksouth", body["location"]!.GetValue<string>());
        Assert.Equal("dev", body["tags"]!["env"]!.GetValue<string>());

        h.Enqueue(HttpStatusCode.OK, """{"name":"rg"}""");
        await rg.EnsureAsync("rg", "uksouth");
        Assert.Equal(3, h.Requests.Count); // no PUT the second time
    }

    [Fact]
    public async Task Provider_state_and_register()
    {
        var (arm, h) = Make.Arm();
        h.Enqueue(HttpStatusCode.OK, """{"registrationState":"NotRegistered"}""").Enqueue(HttpStatusCode.OK, "{}");
        var rg = new ResourceGroups(arm, Make.Sub);
        Assert.Equal("NotRegistered", await rg.ProviderStateAsync("Microsoft.DeviceRegistry"));
        await rg.RegisterProviderAsync("Microsoft.DeviceRegistry");
        Assert.Equal(HttpMethod.Post, h.Requests[1].Method);
        Assert.Contains("/providers/Microsoft.DeviceRegistry/register?api-version=2021-04-01", h.Requests[1].Uri.ToString());
    }

    [Fact]
    public async Task Hub_ensure_puts_sku_and_waits_for_the_operation()
    {
        var (arm, h) = Make.Arm();
        h.Enqueue(HttpStatusCode.NotFound, "{}")
         .Enqueue(HttpStatusCode.Created, """{"name":"hub1","properties":{"provisioningState":"Accepted"}}""", ("Azure-AsyncOperation", "https://management.azure.com/op/1"))
         .Enqueue(HttpStatusCode.OK, """{"status":"Succeeded"}""")
         .Enqueue(HttpStatusCode.OK, """{"name":"hub1","properties":{"provisioningState":"Succeeded","hostName":"hub1.azure-devices.net"}}""");
        var hub = await new IotHubs(arm, Make.Sub, Make.Rg).EnsureAsync("hub1", "uksouth", "B1", 2);
        Assert.Equal("hub1.azure-devices.net", IotHubs.HostName(hub));
        Assert.Contains("/resourceGroups/rg-test/providers/Microsoft.Devices/IotHubs/hub1?api-version=2023-06-30", h.Requests[1].Uri.ToString());
        var body = JsonNode.Parse(h.Requests[1].Body!)!;
        Assert.Equal("B1", body["sku"]!["name"]!.GetValue<string>());
        Assert.Equal(2, body["sku"]!["capacity"]!.GetValue<int>());
    }

    [Fact]
    public async Task Dps_ensure_without_hubs_has_no_hub_list_and_reports_the_id_scope()
    {
        var (arm, h) = Make.Arm();
        h.Enqueue(HttpStatusCode.NotFound, "{}").Enqueue(HttpStatusCode.OK, """{"properties":{"provisioningState":"Succeeded","idScope":"0ne0012345"}}""");
        var dps = await new ProvisioningServices(arm, Make.Sub, Make.Rg).EnsureAsync("dps1", "uksouth");
        Assert.Equal("0ne0012345", ProvisioningServices.IdScope(dps));
        var body = JsonNode.Parse(h.Requests[1].Body!)!;
        Assert.Null(body["properties"]!["iotHubs"]);
        Assert.Contains("api-version=2025-02-01-preview", h.Requests[1].Uri.ToString());
    }

    [Fact]
    public async Task Adr_device_lifecycle_uses_the_right_paths_versions_and_bodies()
    {
        var (arm, h) = Make.Arm();
        var adr = new Adr(arm, Make.Sub, Make.Rg, "ns1");
        h.Enqueue(HttpStatusCode.OK, """{"name":"d1"}""");
        await adr.CreateDeviceAsync("d1", "uksouth", enabled: false, new JsonObject { ["manufacturer"] = "Contoso" });
        var put = h.Requests[0];
        Assert.Equal(HttpMethod.Put, put.Method);
        Assert.Contains("/providers/Microsoft.DeviceRegistry/namespaces/ns1/registryDevices/d1?api-version=2026-11-01", put.Uri.ToString());
        var body = JsonNode.Parse(put.Body!)!;
        Assert.Equal("Disabled", body["properties"]!["enablementState"]!.GetValue<string>());
        Assert.Equal("Contoso", body["properties"]!["manufacturer"]!.GetValue<string>());

        h.Enqueue(HttpStatusCode.OK, """{"name":"d1"}""");
        await adr.SetEnabledAsync("d1", true);
        Assert.Equal(HttpMethod.Patch, h.Requests[1].Method);
        Assert.Equal("Enabled", JsonNode.Parse(h.Requests[1].Body!)!["properties"]!["enablementState"]!.GetValue<string>());

        h.Enqueue(HttpStatusCode.OK, "{}");
        await adr.RevokeCertificatesAsync("d1", "default");
        Assert.Contains("/registryDevices/d1/authenticationProfiles/default/revokeCertificates?api-version=2026-11-02-preview", h.Requests[2].Uri.ToString());

        h.Enqueue(HttpStatusCode.NotFound, "{}");
        Assert.False(await adr.DeleteDeviceAsync("gone"));
    }

    [Fact]
    public async Task Adr_list_follows_next_link()
    {
        var (arm, h) = Make.Arm();
        h.Enqueue(HttpStatusCode.OK, """{"value":[{"name":"a"}],"nextLink":"https://management.azure.com/next?x=1"}""")
         .Enqueue(HttpStatusCode.OK, """{"value":[{"name":"b"}]}""");
        var names = new List<string>();
        await foreach (var d in new Adr(arm, Make.Sub, Make.Rg, "ns1").ListDevicesAsync())
            names.Add(d["name"]!.GetValue<string>());
        Assert.Equal(["a", "b"], names);
    }
}
