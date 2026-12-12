using System.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace Shipyard.Edge;

/// <summary>Linux commands in a WSL distribution, and the scheduled task that keeps it running.</summary>
internal sealed partial class Wsl(ProcessRunner run)
{
    public static string Distro(string name) =>
        DistroName().IsMatch(name) ? name : throw new ArgumentException($"'{name}' is not a WSL distribution name.");

    public static string User(string name) =>
        UserName().IsMatch(name) && name != "root" ? name
            : throw new ArgumentException($"'{name}' is not a Linux user name: lowercase letters, digits, '_' or '-', not root.");

    /// <summary>False when WSL itself is missing: listing also fails when WSL is there without any distribution.</summary>
    public async Task<bool> IsInstalledAsync(CancellationToken ct)
    {
        try
        {
            return await run("wsl.exe", ["--status"], _ => { }, ct).ConfigureAwait(false) == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    /// <summary>The distributions, or null when there is none to list.</summary>
    public async Task<IReadOnlyList<string>?> DistributionsAsync(CancellationToken ct)
    {
        var lines = new List<string>();
        var exit = await run("wsl.exe", ["--list", "--quiet"], lines.Add, ct).ConfigureAwait(false);
        return exit != 0 ? null
            : [.. lines.Select(l => l.Replace("\0", "", StringComparison.Ordinal).Trim()).Where(l => l.Length > 0 && !l.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase))];
    }

    public Task<int> CommandAsync(IReadOnlyList<string> arguments, Action<string> onLine, CancellationToken ct) => run("wsl.exe", arguments, onLine, ct);

    /// <summary>
    /// Runs a bash script. It travels in base64 because wsl.exe reads the command line again and changes quotes and '$'.
    /// </summary>
    public async Task ScriptAsync(string distro, string script, Action<string> onLine, CancellationToken ct, bool asRoot = false)
    {
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(script.ReplaceLineEndings("\n")));
        List<string> arguments = ["-d", Distro(distro)];
        if (asRoot)
            arguments.AddRange(["-u", "root"]);
        arguments.AddRange(["--", "bash", "-c", $"echo {encoded} | base64 -d | bash"]);
        var exit = await run("wsl.exe", arguments, onLine, ct).ConfigureAwait(false);
        if (exit != 0)
            throw new InvalidOperationException($"The command in {distro} ended with exit code {exit}: see the log.");
    }

    public async Task<string> ReadAsync(string distro, string script, CancellationToken ct, bool asRoot = false)
    {
        var lines = new List<string>();
        await ScriptAsync(distro, script, lines.Add, ct, asRoot).ConfigureAwait(false);
        return string.Join('\n', lines);
    }

    public static string KeepAliveTask(string distro) => "AzureIoTShipyard-WslKeepAlive-" + Distro(distro);

    /// <summary>The process that keeps the distribution on. The odd duration (31 years) tells it apart from any other sleep.</summary>
    public const string KeepAliveCommand = "sleep 1000000000";

    /// <summary>
    /// WSL stops a distribution seconds after its last process: k3s and the Arc agents die and Azure sees the cluster offline.
    /// A task of the user keeps one <c>wsl.exe</c> attached: at logon, now, and again every five minutes if it ended.
    /// <c>conhost --headless</c> gives it a console without a window: started directly, it opens a terminal that the user can close.
    /// </summary>
    public static string KeepAliveXml(string distro, string user, DateTime now)
    {
        var id = SecurityElement.Escape(user);
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Keeps the WSL distribution with k3s running (Azure IoT Shipyard).</Description></RegistrationInfo>
              <Triggers>
                <LogonTrigger><Repetition><Interval>PT5M</Interval></Repetition><UserId>{id}</UserId></LogonTrigger>
                <TimeTrigger><StartBoundary>{now:yyyy-MM-ddTHH:mm:ss}</StartBoundary><Repetition><Interval>PT5M</Interval></Repetition></TimeTrigger>
              </Triggers>
              <Principals><Principal id="Author"><UserId>{id}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Hidden>true</Hidden>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RestartOnFailure><Interval>PT1M</Interval><Count>3</Count></RestartOnFailure>
              </Settings>
              <Actions Context="Author"><Exec><Command>conhost.exe</Command><Arguments>--headless wsl.exe -d {Distro(distro)} --exec {KeepAliveCommand}</Arguments></Exec></Actions>
            </Task>
            """;
    }

    public async Task KeepAliveAsync(string distro, Action<string> onLine, CancellationToken ct)
    {
        var task = KeepAliveTask(distro);
        var file = Path.Combine(Path.GetTempPath(), task + ".xml");
        await File.WriteAllTextAsync(file, KeepAliveXml(distro, $@"{Environment.UserDomainName}\{Environment.UserName}", DateTime.Now), Encoding.Unicode, ct).ConfigureAwait(false);
        try
        {
            if (await run("schtasks.exe", ["/Create", "/TN", task, "/XML", file, "/F"], onLine, ct).ConfigureAwait(false) != 0)
                throw new InvalidOperationException($"The scheduled task {task} was not created: see the log.");
        }
        finally
        {
            File.Delete(file);
        }

        await run("schtasks.exe", ["/Run", "/TN", task], onLine, ct).ConfigureAwait(false);
        onLine($"Scheduled task {task}: {distro} stays on.");
    }

    public Task<int> StartKeepAliveAsync(string distro, Action<string> onLine, CancellationToken ct) => run("schtasks.exe", ["/Run", "/TN", KeepAliveTask(distro)], onLine, ct);

    public async Task<bool> RemoveKeepAliveAsync(string distro, Action<string> onLine, CancellationToken ct)
    {
        var task = KeepAliveTask(distro);
        await run("schtasks.exe", ["/End", "/TN", task], _ => { }, ct).ConfigureAwait(false);
        // Ending the task stops conhost, not the wsl.exe under it: end the Linux process, so that wsl.exe returns.
        await run("wsl.exe", ["-d", Distro(distro), "--exec", "pkill", "-fx", KeepAliveCommand], _ => { }, ct).ConfigureAwait(false);
        return await run("schtasks.exe", ["/Delete", "/TN", task, "/F"], onLine, ct).ConfigureAwait(false) == 0;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z")]
    private static partial Regex DistroName();

    [GeneratedRegex(@"\A[a-z_][a-z0-9_-]{0,31}\z")]
    private static partial Regex UserName();
}
