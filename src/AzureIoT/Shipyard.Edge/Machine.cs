using System.Diagnostics;
using System.Text;

namespace Shipyard.Edge;

/// <summary>Runs a program on this machine, passing each output line on, and returns its exit code.</summary>
public delegate Task<int> ProcessRunner(string file, IReadOnlyList<string> arguments, Action<string> onLine, CancellationToken cancellationToken);

/// <summary>The default <see cref="ProcessRunner"/>: no shell in between, arguments passed one by one.</summary>
public static class Processes
{
    /// <summary>Runs the program; standard output and error arrive as lines. Cancelling kills the process tree.</summary>
    public static async Task<int> RunAsync(string file, IReadOnlyList<string> arguments, Action<string> onLine, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        // wsl.exe writes UTF-16 without it.
        start.Environment["WSL_UTF8"] = "1";
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {file}.");
        // Nothing can be typed here: a program that asks gets end of file instead of waiting for ever.
        process.StandardInput.Close();

        async Task Pump(StreamReader reader)
        {
            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                if (line.Length > 0)
                    onLine(line);
            }
        }

        try
        {
            await Task.WhenAll(Pump(process.StandardOutput), Pump(process.StandardError), process.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }

        return process.ExitCode;
    }
}
