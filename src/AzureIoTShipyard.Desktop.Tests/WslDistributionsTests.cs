using System.Text;
using AzureIoTShipyard.Desktop.Core;
using Xunit;

namespace AzureIoTShipyard.Desktop.Tests;

/// <summary>Parsing of wsl.exe output: pure text, no WSL is started.</summary>
public sealed class WslDistributionsTests
{
    private const string OnlineEnglish = """
        The following is a list of valid distributions that can be installed.
        Install using 'wsl.exe --install <Distro>'.

        NAME                            FRIENDLY NAME
        Ubuntu                          Ubuntu
        Ubuntu-26.04                    Ubuntu 26.04 LTS
        Ubuntu-24.04                    Ubuntu 24.04 LTS
        Debian                          Debian GNU/Linux
        """;

    // Windows in Italian: the header words differ, the table does not.
    private const string OnlineItalian = """
        Di seguito è riportato un elenco di distribuzioni valide che possono essere installate.
        Installare usando 'wsl.exe --install <Distro>'.

        NOME                            NOME VISUALIZZATO
        Ubuntu-26.04                    Ubuntu 26.04 LTS
        kali-linux                      Kali Linux Rolling
        """;

    [Fact]
    public void TheOnlineTableIsParsedWhateverTheLanguageOfTheHeader()
    {
        Assert.Equal(["Ubuntu", "Ubuntu-26.04", "Ubuntu-24.04", "Debian"], WslDistributions.ParseOnline(OnlineEnglish).Select(d => d.Name));
        Assert.Equal("Ubuntu 26.04 LTS", WslDistributions.ParseOnline(OnlineEnglish).Single(d => d.Name == "Ubuntu-26.04").Friendly);
        Assert.Equal(["Ubuntu-26.04", "kali-linux"], WslDistributions.ParseOnline(OnlineItalian).Select(d => d.Name));
    }

    [Fact]
    public void InstalledDistributionsSkipTheDockerOnesAndTheDefaultMarker()
        => Assert.Equal(["Ubuntu-24.04", "Debian"], WslDistributions.ParseInstalled("Ubuntu-24.04 (Default)\r\ndocker-desktop\r\nDebian\r\n"));

    [Fact]
    public void WslOutputIsDecodedFromUtf16AndUtf8()
    {
        Assert.Equal("Ubuntu-24.04\r\n", WslDistributions.Decode(Encoding.Unicode.GetBytes("\uFEFFUbuntu-24.04\r\n")));
        Assert.Equal("Ubuntu-24.04\r\n", WslDistributions.Decode(Encoding.UTF8.GetBytes("Ubuntu-24.04\r\n")));
        Assert.Equal("", WslDistributions.Decode([]));
    }

    [Fact]
    public void InstalledComeFirstThenTheInstallableOnes()
    {
        var choices = WslDistributions.Build("Ubuntu-24.04\r\n", OnlineEnglish, wslAnswered: true);
        Assert.Equal("Ubuntu-24.04", choices[0].Value);
        Assert.StartsWith("installata", choices[0].Details);
        Assert.Contains("Ubuntu 24.04 LTS", choices[0].Details);
        Assert.Contains(choices, c => c.Value == "Ubuntu-26.04" && c.Details.Contains("da installare"));
        Assert.Single(choices, c => c.Value == "Ubuntu-24.04"); // not listed twice
    }

    [Fact]
    public void WithoutWslTheDefaultDistributionIsStillOfferedAndSaysWslWillBeInstalled()
    {
        var choices = WslDistributions.Build("", "", wslAnswered: false);
        Assert.Equal(WslDistributions.Default, choices[0].Value);
        Assert.Equal("Ubuntu-26.04", WslDistributions.Default);
        Assert.Contains("WSL non installato", choices[0].Details);
        // WSL answers but has no distribution: only the installable ones are listed.
        Assert.DoesNotContain(WslDistributions.Build("", OnlineEnglish, wslAnswered: true), c => c.Details.StartsWith("installata"));
    }
}
