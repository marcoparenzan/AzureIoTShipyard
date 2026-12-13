using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shipyard.Module;

/// <summary>What a name is composed from. Environment and region may be empty.</summary>
public sealed record NameParts(string Project, string Environment = "", string Region = "");

/// <summary>
/// How resources are named. The application asks it for a suggestion; the user can always type another name.
/// Replace it to apply another convention in code; to change only the pattern, see <see cref="TemplateNaming"/>.
/// </summary>
public interface INamingConvention
{
    /// <summary>The name of a resource of the given kind (<c>resourceGroup</c>, <c>hubName</c>, <c>dpsName</c>...).</summary>
    string Suggest(string kind, NameParts parts);
}

/// <summary>
/// One template per kind, with the tokens <c>{project}</c>, <c>{env}</c> and <c>{region}</c> (three letters). The defaults
/// compose <c>{project}{role}{env}{region}</c> without separators, and no role for a resource group. A JSON file such as
/// <c>{ "hubName": "iot-{project}-{env}-{region}" }</c> replaces the templates of the kinds it names.
/// </summary>
public sealed partial class TemplateNaming : INamingConvention
{
    private static readonly Dictionary<string, (string Template, int MaxLength)> Defaults = new(StringComparer.OrdinalIgnoreCase)
    {
        ["resourceGroup"] = ("{project}{env}{region}", 90),
        ["hubName"] = ("{project}hub{env}{region}", 50),
        ["dpsName"] = ("{project}dps{env}{region}", 64),
        ["adrNamespace"] = ("{project}adr{env}{region}", 63),
        ["issuingCa"] = ("{project}ica{env}{region}", 63),
        ["certificatePolicy"] = ("{project}cp{env}{region}", 63),
    };

    private static readonly Dictionary<string, string> RegionCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["westeurope"] = "weu", ["northeurope"] = "neu", ["uksouth"] = "uks", ["ukwest"] = "ukw", ["francecentral"] = "frc",
        ["germanywestcentral"] = "gwc", ["switzerlandnorth"] = "szn", ["swedencentral"] = "sdc", ["norwayeast"] = "noe",
        ["polandcentral"] = "plc", ["italynorth"] = "itn", ["spaincentral"] = "spc", ["eastus"] = "eus", ["eastus2"] = "eu2",
        ["centralus"] = "cus", ["northcentralus"] = "ncu", ["southcentralus"] = "scu", ["westcentralus"] = "wcu",
        ["westus"] = "wus", ["westus2"] = "wu2", ["westus3"] = "wu3", ["canadacentral"] = "cac", ["canadaeast"] = "cae",
        ["brazilsouth"] = "brs", ["mexicocentral"] = "mxc", ["eastasia"] = "eas", ["southeastasia"] = "sea",
        ["japaneast"] = "jpe", ["japanwest"] = "jpw", ["koreacentral"] = "krc", ["australiaeast"] = "aue",
        ["australiasoutheast"] = "aus", ["newzealandnorth"] = "nzn", ["centralindia"] = "cin", ["southindia"] = "sin",
        ["uaenorth"] = "uan", ["qatarcentral"] = "qac", ["israelcentral"] = "isc", ["southafricanorth"] = "san",
    };

    private readonly string? file;

    /// <param name="file">The JSON file with the templates to replace; read at each suggestion, ignored when missing.</param>
    public TemplateNaming(string? file = null) => this.file = file;

    /// <summary>The kinds this convention knows.</summary>
    public static IReadOnlyCollection<string> Kinds => Defaults.Keys;

    /// <inheritdoc />
    public string Suggest(string kind, NameParts parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (!Defaults.TryGetValue(kind, out var rule))
            throw new ArgumentException($"No naming rule for '{kind}'.", nameof(kind));
        var project = Token(parts.Project);
        if (project.Length == 0)
            throw new ArgumentException("A name needs a project.", nameof(parts));
        var template = Overrides().GetValueOrDefault(kind, rule.Template);
        var region = Token(parts.Region);
        region = RegionCodes.GetValueOrDefault(region, region.Length > 3 ? region[..3] : region);

        string Compose(string p) => Hyphens().Replace(template.Replace("{project}", p).Replace("{env}", Token(parts.Environment)).Replace("{region}", region), "-").Trim('-');

        var name = Compose(project);
        // The project name gives way to the type's limit.
        if (name.Length > rule.MaxLength && template.Contains("{project}"))
            name = Compose(project[..Math.Max(1, project.Length - (name.Length - rule.MaxLength))]);
        if (name.Contains('{') || name.Length > rule.MaxLength)
            throw new InvalidOperationException($"The template of '{kind}' gives '{name}': unknown token or longer than {rule.MaxLength} characters.");
        return name;
    }

    private Dictionary<string, string> Overrides()
    {
        if (file is null || !File.Exists(file))
            return [];
        var read = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) ?? [];
        return new Dictionary<string, string>(read, StringComparer.OrdinalIgnoreCase);
    }

    private static string Token(string? value) => NotLetterOrDigit().Replace((value ?? "").Trim().ToLowerInvariant(), "");

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotLetterOrDigit();

    [GeneratedRegex("-{2,}")]
    private static partial Regex Hyphens();
}
