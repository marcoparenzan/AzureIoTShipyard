using System.Text;
using System.Text.RegularExpressions;

namespace AzureIoTShipyard.Desktop.Core;

/// <summary>
/// The WSL distributions to choose from: the installed ones (<c>wsl --list --quiet</c>) and the ones that can be installed (<c>wsl --list --online</c>).
/// Pure parsing, no process is started here. wsl.exe writes UTF-16 (or UTF-8 with WSL_UTF8=1) and localizes its headers, so the parsing does not depend on the language.
/// </summary>
public static class WslDistributions
{
    /// <summary>Default distribution of the Kubernetes procedure.</summary>
    public const string Default = "Ubuntu-26.04";

    // Offered when wsl.exe cannot list anything (WSL not installed): `wsl --install` will install both WSL and the distribution.
    private static readonly (string Name, string Friendly)[] Fallback =
    [
        ("Ubuntu-26.04", "Ubuntu 26.04 LTS"), ("Ubuntu-24.04", "Ubuntu 24.04 LTS"), ("Ubuntu-22.04", "Ubuntu 22.04 LTS"), ("Debian", "Debian GNU/Linux")
    ];

    /// <summary>wsl.exe output is UTF-16LE (NUL bytes) unless WSL_UTF8=1 asked for UTF-8.</summary>
    public static string Decode(byte[] bytes)
    {
        if (bytes.Length == 0) return "";
        var text = Array.IndexOf(bytes, (byte)0) >= 0 ? Encoding.Unicode.GetString(bytes) : Encoding.UTF8.GetString(bytes);
        return text.TrimStart('﻿');
    }

    /// <summary>Names of the installed distributions; the Docker Desktop ones are internal and cannot host k3s.</summary>
    public static IReadOnlyList<string> ParseInstalled(string text)
        => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Replace("(Default)", "", StringComparison.OrdinalIgnoreCase).Replace("*", "").Trim())
            .Where(name => name.Length > 0 && Regex.IsMatch(name, @"^[A-Za-z0-9][A-Za-z0-9._-]*$") && !name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    // "NAME   FRIENDLY NAME" table: a name, two or more spaces, the friendly name. The header is the one written in capitals (NAME, NOME, NOM...).
    private static readonly Regex OnlineRow = new(@"^\s*(?<name>[A-Za-z0-9][A-Za-z0-9._-]*)\s{2,}(?<friendly>\S.*?)\s*$", RegexOptions.Compiled);

    public static IReadOnlyList<(string Name, string Friendly)> ParseOnline(string text)
    {
        var rows = new List<(string, string)>();
        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var match = OnlineRow.Match(line);
            if (!match.Success) continue;
            var name = match.Groups["name"].Value;
            if (name == name.ToUpperInvariant() && name.Any(char.IsLetter)) continue; // table header
            rows.Add((name, match.Groups["friendly"].Value));
        }
        return rows;
    }

    /// <summary>Installed distributions first, then the installable ones; without any answer from wsl.exe, the fallback list says WSL will be installed.</summary>
    public static IReadOnlyList<ResourceChoice> Build(string installedText, string onlineText, bool wslAnswered)
    {
        var installed = ParseInstalled(installedText);
        var online = ParseOnline(onlineText);
        var friendly = online.ToDictionary(o => o.Name, o => o.Friendly, StringComparer.OrdinalIgnoreCase);
        var choices = new List<ResourceChoice>();
        foreach (var name in installed)
            choices.Add(new(name, name, "installata" + (friendly.TryGetValue(name, out var f) ? " · " + f : "")));
        if (!wslAnswered && installed.Count == 0 && online.Count == 0)
        {
            choices.AddRange(Fallback.Select(d => new ResourceChoice(d.Name, d.Name, d.Friendly + " · WSL non installato: verrà installato con la distribuzione (serve un riavvio)")));
            return choices;
        }
        foreach (var (name, fr) in online)
            if (!installed.Contains(name, StringComparer.OrdinalIgnoreCase))
                choices.Add(new(name, name, fr + " · da installare"));
        return choices;
    }
}
