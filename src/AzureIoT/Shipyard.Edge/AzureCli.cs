namespace Shipyard.Edge;

/// <summary>
/// The Azure CLI of Windows, for the few operations that are not a plain Azure API: connecting a cluster to Arc (it also installs
/// a Helm chart) and the Azure IoT Operations deployments (templates inside the CLI extension).
/// </summary>
internal sealed class AzureCli(ProcessRunner run, (string File, string[] Prefix)? program = null)
{
    /// <summary>The program and the first arguments: the CLI's own Python, so that no cmd.exe reads the arguments again.</summary>
    public static (string File, string[] Prefix) Locate(string? path = null)
    {
        foreach (var folder in (path ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!File.Exists(Path.Combine(folder, "az.cmd")))
                continue;
            var python = Path.Combine(Path.GetDirectoryName(folder.TrimEnd('\\', '/'))!, "python.exe");
            if (File.Exists(python))
                return (python, ["-IBm", "azure.cli"]);
        }

        return OperatingSystem.IsWindows()
            ? throw new InvalidOperationException("The Azure CLI was not found on PATH: this operation needs it (winget install Microsoft.AzureCLI).")
            : ("az", []);
    }

    public async Task RunAsync(IReadOnlyList<string> arguments, Action<string> onLine, CancellationToken ct)
    {
        var (file, prefix) = program ?? Locate();
        onLine("az " + string.Join(' ', arguments));
        var errors = new List<string>();
        var exit = await run(file, [.. prefix, .. arguments], line =>
        {
            if (line.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase) || line.Contains("claims-challenge", StringComparison.Ordinal))
                errors.Add(line);
            onLine(line);
        }, ct).ConfigureAwait(false);
        if (exit != 0)
            throw new InvalidOperationException($"az ended with exit code {exit}. {(errors.Count > 0 ? string.Join(' ', errors) : "See the log; is 'az login' done?")}");
    }
}
