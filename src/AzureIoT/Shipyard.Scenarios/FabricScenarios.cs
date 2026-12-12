using System.Text.Json.Nodes;
using Fabric.Pipelines;

namespace Shipyard.Scenarios;

/// <summary>Telemetry from the IoT Hub to a Fabric Eventhouse (S15) and its removal (S98).</summary>
internal static class FabricScenarios
{
    private const string Table = "Telemetry";

    private static EventstreamToEventhouseSpec Spec(ScenarioSettings s) =>
        new($"{s.NamePrefix}_eh", Table, $"{s.NamePrefix}_es",
            [new("ts", "datetime"), new("deviceId", "string"), new("value", "real"), new("run", "string")]);

    private static string Route(ScenarioSettings s) => $"{s.NamePrefix}-fabric";

    public static async Task RunAsync(ScenarioContext c, CancellationToken ct)
    {
        var s = c.Settings;
        ScenarioContext.Require(c.State.Current, "S4");
        var (workspace, pipeline) = await c.FabricAsync(ct);

        var deployed = await pipeline.DeployAsync(Spec(s), ct);
        c.Log($"     Eventhouse, table and Eventstream are there in {s.FabricWorkspace}");
        await pipeline.WaitUntilRunningAsync(deployed, ct: ct);

        // The key goes from Fabric to the hub resource and is never written or logged.
        var connection = await workspace.SourceConnectionAsync(deployed.EventstreamId, deployed.SourceId, ct);
        await c.Hubs.SetEventHubRouteAsync(s.HubName, Route(s), connection["accessKeys"]!["primaryConnectionString"]!.GetValue<string>(), ct: ct);
        c.Log($"     route {Route(s)} set on {s.HubName}");

        var run = Guid.NewGuid().ToString("N")[..8];
        long rows = 0;
        for (var attempt = 0; attempt < 30 && rows == 0; attempt++)
        {
            // A new route takes a little while: send again every few reads.
            if (attempt % 3 == 0)
            {
                var sent = await c.SendTelemetryAsync(new JsonObject
                {
                    ["ts"] = DateTimeOffset.UtcNow.ToString("o"), ["deviceId"] = s.DeviceId, ["value"] = 21.5, ["run"] = run,
                }, ct);
                if (!sent)
                {
                    c.Verify("the hub accepts the device telemetry", false);
                    return;
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            rows = await pipeline.CountAsync(deployed, Table, $"run == '{run}'", ct);
        }

        c.Verify($"telemetry of {s.DeviceId} in the Eventhouse table {Table} ({rows} row(s))", rows > 0);
    }

    public static async Task RemoveAsync(ScenarioContext c, CancellationToken ct)
    {
        var s = c.Settings;
        var (_, pipeline) = await c.FabricAsync(ct);
        if (await c.Hubs.GetAsync(s.HubName, ct) is not null)
            c.Log($"     hub route: {(await c.Hubs.RemoveEventHubRouteAsync(s.HubName, Route(s), ct) ? "deleted" : "nothing to delete")}");
        var (eventstream, eventhouse) = await pipeline.RemoveAsync(Spec(s), ct);
        c.Log($"     Eventstream: {(eventstream ? "deleted" : "nothing to delete")}, Eventhouse: {(eventhouse ? "deleted with its data" : "nothing to delete")}");
    }
}
