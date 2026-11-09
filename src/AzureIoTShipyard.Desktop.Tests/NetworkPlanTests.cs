using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace AzureIoTShipyard.Desktop.Tests;

/// <summary>The address plan of Azure Network / Azure VM (Shipyard.Network.ps1): pure functions, run locally with PowerShell, never Azure.</summary>
public sealed class NetworkPlanTests
{
    private static string Script
    {
        get
        {
            string? repository = AppContext.BaseDirectory;
            while (repository is not null && !File.Exists(Path.Combine(repository, "procedures", "_shared", "powershell", "Shipyard.Network.ps1")))
                repository = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(repository));
            Assert.NotNull(repository);
            return Path.Combine(repository!, "procedures", "_shared", "powershell", "Shipyard.Network.ps1");
        }
    }

    private static string Pwsh()
    {
        foreach (var name in OperatingSystem.IsWindows() ? new[] { "pwsh.exe", "powershell.exe" } : new[] { "pwsh" })
            foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var file = Path.Combine(directory.Trim('"'), name);
                if (File.Exists(file)) return file;
            }
        return "pwsh";
    }

    private static string Run(string expression)
    {
        var info = new ProcessStartInfo(Pwsh()) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-Command", $". '{Script}'; {expression}" }) info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error + output);
        return output.Trim();
    }

    private static JsonElement Plan(string vnet) => JsonDocument.Parse(Run($"Get-ShipyardBlockPlan '{vnet}' | ConvertTo-Json -Depth 4 -Compress")).RootElement;

    [Theory]
    [InlineData("10.15.0.0/21", "10.15.0.0/22", "10.15.4.0/24", "10.15.7.160/27", "10.15.7.192/27", "10.15.7.224/27", "10.15.5.0/24 10.15.6.0/25 10.15.6.128/25 10.15.7.0/26 10.15.7.64/26 10.15.7.128/27")]
    [InlineData("10.15.8.0/21", "10.15.8.0/22", "10.15.12.0/24", "10.15.15.160/27", "10.15.15.192/27", "10.15.15.224/27", "10.15.13.0/24 10.15.14.0/25 10.15.14.128/25 10.15.15.0/26 10.15.15.64/26 10.15.15.128/27")]
    [InlineData("10.15.16.0/21", "10.15.16.0/22", "10.15.20.0/24", "10.15.23.160/27", "10.15.23.192/27", "10.15.23.224/27", "10.15.21.0/24 10.15.22.0/25 10.15.22.128/25 10.15.23.0/26 10.15.23.64/26 10.15.23.128/27")]
    [InlineData("10.15.24.0/21", "10.15.24.0/22", "10.15.28.0/24", "10.15.31.160/27", "10.15.31.192/27", "10.15.31.224/27", "10.15.29.0/24 10.15.30.0/25 10.15.30.128/25 10.15.31.0/26 10.15.31.64/26 10.15.31.128/27")]
    public void TheBlockPlanIsTheOneOfTheSpreadsheetForEveryEnvironment(string vnet, string aks, string services, string dns, string bastion, string gateway, string spare)
    {
        var plan = Plan(vnet);
        Assert.Equal(aks, plan.GetProperty("Aks").GetString());
        Assert.Equal(services, plan.GetProperty("Services").GetString());
        Assert.Equal(dns, plan.GetProperty("Dns").GetString());
        Assert.Equal(bastion, plan.GetProperty("Bastion").GetString());
        Assert.Equal(gateway, plan.GetProperty("Gateway").GetString());
        Assert.Equal(spare, string.Join(' ', plan.GetProperty("Spare").EnumerateArray().Select(s => s.GetProperty("Cidr").GetString())));
        Assert.Equal("spare-5.0/24 spare-6.0/25 spare-6.128/25 spare-7.0/26 spare-7.64/26 spare-7.128/27", string.Join(' ', plan.GetProperty("Spare").EnumerateArray().Select(s => s.GetProperty("Name").GetString())));
    }

    [Theory]
    [InlineData("10", "15", "auto", "dev", "10.15.0.0/21")]
    [InlineData("10", "15", "auto", "test", "10.15.8.0/21")]
    [InlineData("10", "15", "auto", "prod", "10.15.16.0/21")]
    [InlineData("10", "15", "auto", "stage", "10.15.24.0/21")]
    [InlineData("10", "", "24", "none", "10.15.24.0/21")] // no environment: the block is chosen
    [InlineData("10", "200", "8", "dev", "10.200.8.0/21")]
    [InlineData("172", "", "8", "dev", "172.16.8.0/21")]
    [InlineData("172", "20", "0", "dev", "172.20.0.0/21")]
    [InlineData("192.168", "", "16", "dev", "192.168.16.0/21")]
    public void TheVNetPrefixFollowsFamilySecondOctetAndBlock(string family, string second, string block, string environment, string expected) =>
        Assert.Equal(expected, Run($"Get-ShipyardVNetPrefix -Family '{family}' -Second '{second}' -Block '{block}' -Environment '{environment}'"));

    [Theory]
    [InlineData("10", "", "auto", "none")] // no default block without a known environment
    [InlineData("10", "", "auto", "custom")]
    [InlineData("10", "", "5", "dev")]
    [InlineData("172", "40", "0", "dev")]
    [InlineData("172", "10", "0", "dev")]
    [InlineData("11", "", "0", "dev")]
    public void InvalidChoicesAreRejected(string family, string second, string block, string environment)
    {
        var info = new ProcessStartInfo(Pwsh()) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-Command", $". '{Script}'; try {{ Get-ShipyardVNetPrefix -Family '{family}' -Second '{second}' -Block '{block}' -Environment '{environment}'; 'NOERROR' }} catch {{ 'REJECTED' }}" }) info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        Assert.Equal("REJECTED", process.StandardOutput.ReadToEnd().Trim());
        process.WaitForExit();
    }

    [Fact]
    public void EveryFamilyAndBlockGivesNonOverlappingSubnetsInsideTheVNet()
    {
        var problems = Run("""
            $found = @()
            foreach ($cfg in @(@('10','15'), @('10','0'), @('172','16'), @('172','31'), @('192.168',''))) {
                foreach ($block in '0','8','16','24') {
                    $prefix = Get-ShipyardVNetPrefix -Family $cfg[0] -Second $cfg[1] -Block $block -Environment 'dev'
                    $plan = Get-ShipyardBlockPlan $prefix
                    $vnet = ConvertTo-CidrRange $prefix
                    $ranges = @($plan.Aks, $plan.Services, $plan.Dns, $plan.Bastion, $plan.Gateway) + @($plan.Spare | ForEach-Object { $_.Cidr }) | ForEach-Object { ConvertTo-CidrRange $_ }
                    for ($i = 0; $i -lt $ranges.Count; $i++) {
                        if ($ranges[$i].Start -lt $vnet.Start -or $ranges[$i].End -gt $vnet.End) { $found += "$prefix outside: $($ranges[$i].Text)" }
                        for ($j = $i + 1; $j -lt $ranges.Count; $j++) {
                            if ($ranges[$i].Start -le $ranges[$j].End -and $ranges[$j].Start -le $ranges[$i].End) { $found += "$prefix overlap: $($ranges[$i].Text) / $($ranges[$j].Text)" }
                        }
                    }
                }
            }
            "problems=$($found.Count) $($found -join '; ')"
            """);
        Assert.Equal("problems=0", problems);
    }
}
