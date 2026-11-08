using System.Diagnostics;
namespace AzureIoTShipyard.Desktop.Core;

public sealed record PrerequisiteResult(string Name, bool Available, string Detail);
public sealed record ProbeResult(int Code, string Output);
/// <summary>Read-only local probes: no installation, login or cloud mutation.</summary>
public sealed class LocalPrerequisiteService
{
    private readonly Func<string, IReadOnlyList<string>, CancellationToken, Task<ProbeResult>> probe;
    public LocalPrerequisiteService() : this(ProbeAsync) { }
    public LocalPrerequisiteService(Func<string, IReadOnlyList<string>, CancellationToken, Task<ProbeResult>> probe) => this.probe = probe;
    public async Task<IReadOnlyList<PrerequisiteResult>> CheckAsync(CancellationToken token)
    {
        var results = new List<PrerequisiteResult>();
        async Task<ProbeResult> Check(string exe, IReadOnlyList<string> args)
        {
            try { return await probe(exe,args,token); }
            catch(OperationCanceledException) when(token.IsCancellationRequested) { throw; }
            catch(Exception ex) { return new(-1,ex.Message); }
        }
        var ps = await Check("pwsh", ["-NoLogo","-NoProfile","-NonInteractive","-Command","$PSVersionTable.PSVersion.ToString()"]);
        var executable = "pwsh";
        if(ps.Code != 0) { executable = "powershell.exe"; ps = await Check(executable,["-NoLogo","-NoProfile","-NonInteractive","-Command","$PSVersionTable.PSVersion.ToString()"]); }
        results.Add(new("PowerShell",ps.Code == 0, ps.Output.Trim()));
        if(ps.Code == 0)
        {
            var azModule = await Check(executable,["-NoLogo","-NoProfile","-NonInteractive","-Command","$m = Get-Module -ListAvailable Az.Accounts | Sort-Object Version -Descending | Select-Object -First 1; if (-not $m) { exit 2 }; $m.Version.ToString()"]);
            results.Add(new("Az.Accounts",azModule.Code == 0,azModule.Code == 0 ? azModule.Output.Trim() : "Installa da PowerShell: Install-Module Az.Accounts -Scope CurrentUser"));
        }
        else results.Add(new("Az.Accounts",false,"Non verificabile senza PowerShell"));
        // Azure CLI's MSI launcher on Windows is az.cmd; avoid shell interpretation of user data.
        var az = await Check("az",["version","--output","json"]);
        results.Add(new("Azure CLI",az.Code == 0,az.Code == 0 ? az.Output.Trim() : "Azure CLI non disponibile nel PATH: " + az.Output.Trim()));
        if(az.Code == 0)
        {
            var extension = await Check("az",["extension","show","--name","azure-iot","--query","version","--output","tsv"]);
            results.Add(new("azure-iot",extension.Code == 0,extension.Code == 0 ? extension.Output.Trim() : "Estensione mancante: az extension add --name azure-iot"));
        }
        else results.Add(new("azure-iot",false,"Non verificabile senza Azure CLI"));
        return results;
    }
    private static async Task<ProbeResult> ProbeAsync(string executable,IReadOnlyList<string> args,CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var info = new ProcessStartInfo(executable) { UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true };
        if(OperatingSystem.IsWindows() && executable == "az")
        {
            var python = new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) }
                .Select(root => Path.Combine(root,"Microsoft SDKs","Azure","CLI2","python.exe")).FirstOrDefault(File.Exists);
            if(python is not null) { info.FileName=python; info.ArgumentList.Add("-m"); info.ArgumentList.Add("azure.cli"); }
        }
        foreach(var arg in args) info.ArgumentList.Add(arg);
        using var process = new Process { StartInfo=info };
        if(!process.Start()) return new(-1,"Avvio non riuscito");
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(timeout.Token); }
        catch(OperationCanceledException) { if(!process.HasExited) process.Kill(entireProcessTree:true); await process.WaitForExitAsync(CancellationToken.None); if(token.IsCancellationRequested) throw; return new(-1,"Tempo massimo di verifica superato (20s)"); }
        return new(process.ExitCode,(await stdout) + (await stderr));
    }
}
