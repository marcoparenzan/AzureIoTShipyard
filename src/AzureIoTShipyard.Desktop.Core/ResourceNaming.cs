using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AzureIoTShipyard.Desktop.Core;

/// <summary>
/// Inputs of a name composition. Environment, region and index are optional tokens: when empty they are omitted. Module: null = the rule default, "" = none, text = that module.
/// Code: second level of a project (the AIO deployment): it follows the project name.
/// Flags: UseEnvironment and UseRegion (normally on) and UseHash (normally off) switch the token for this one name; the full information always lives in the resource tags.
/// </summary>
public sealed record NamingContext(string Project, string Region = "", string SubscriptionId = "", string Index = "", string Environment = "", string? Module = null, bool UseEnvironment = true, bool UseRegion = true, bool UseHash = false, string Code = "");

/// <summary>Naming rule of one resource type.</summary>
/// <param name="Role">Default module token of the type, for example "hub" or "adr".</param>
/// <param name="Compact">The type allows no hyphens (Storage Account, schema registry): only affects validation, composed names never contain separators.</param>
/// <param name="StartsWithLetter">Key Vault: the name must start with a letter.</param>
/// <param name="AllowModule">False for resource groups: their name never carries a module (the role of the resources they contain), not even when typed.</param>
/// <param name="CodeParameter">Id of the form parameter that holds the code (aioCode) this name belongs to; null = the name has no code.</param>
/// <param name="ModuleByDefault">Several resources of this type live in one project or scope (CAs, identities...; never resource groups, whose name must not carry the suffix of the resources they hold): the module is part of the name unless the user turns it off.</param>
public sealed record NamingRule(string Role, int MinLength = 3, int MaxLength = 63, bool Compact = false, bool StartsWithLetter = false, bool ModuleByDefault = true, bool AllowModule = true, string? CodeParameter = null);

/// <summary>
/// Single place where resource names are composed: <c>{project}[{module}][{env}][{region}][{nn}][{hash}]</c>, lowercase, no separators (like a storage account).
/// The module is optional and only needed when the plain name would collide with another resource of the same type.
/// Scripts receive the final name as a parameter and never compose it; the user can always overwrite the suggestion.
/// </summary>
public static class ResourceNaming
{
    // Keys are "procedureId:parameterId" (most specific) or "parameterId".
    private static readonly Dictionary<string, NamingRule> Rules = new(StringComparer.OrdinalIgnoreCase)
    {
        // Resource groups hold several kinds of resources: the proposed name never carries a resource role (hub, adr, aio...). The user can still add a module.
        ["azure-iot-adr:resourceGroup"] = new("adr", AllowModule: false),
        ["azure-iot-hub:resourceGroup"] = new("hub", AllowModule: false),
        // The AIO resource group is dedicated (cluster Arc and AIO instance): its code (aioCode, "aio" by default) names it, 
        ["azure-aio:resourceGroup"] = new("aio", AllowModule: false, CodeParameter: "aioCode"),
        ["azure-kubernetes:resourceGroup"] = new("aio", AllowModule: false, CodeParameter: "aioCode"),
        ["adrResourceGroup"] = new("adr", AllowModule: false),
        ["hubName"] = new("hub", 3, 50),
        ["dpsName"] = new("dps", 3, 64),
        ["namespaceName"] = new("adr"),
        ["rootCaName"] = new("rca"),
        ["issuingCaName"] = new("ica"),
        ["policyName"] = new("cp"),
        ["enrollmentId"] = new("enroll", 3, 128),
        ["dpsLinkName"] = new("dpslink"),
        ["hubLinkName"] = new("hublink"),
        ["clusterName"] = new("arc"),
        ["storageAccount"] = new("st", 3, 24, Compact: true),
        ["keyVault"] = new("kv", 3, 24, StartsWithLetter: true),
        ["secretsIdentity"] = new("secrets", 3, 128),
        ["opsIdentity"] = new("ops", 3, 128),
        ["schemaRegistry"] = new("sr", 3, 24, Compact: true),
        ["customLocation"] = new("cl"),
        ["instanceName"] = new("aio"),
    };

    public static NamingRule? RuleFor(string procedureId, string parameterId)
        => Rules.TryGetValue(procedureId + ":" + parameterId, out var specific) ? specific
         : Rules.GetValueOrDefault(parameterId);

    public static bool HasRule(string procedureId, string parameterId) => RuleFor(procedureId, parameterId) is not null;

    /// <summary>Composes the suggested name, or null when no rule exists or the project name is empty.</summary>
    public static string? Suggest(string procedureId, string parameterId, NamingContext context)
    {
        var rule = RuleFor(procedureId, parameterId);
        return rule is null ? null : Compose(rule, context);
    }

    /// <summary>The module that will be used for this rule and context: the explicit one, the rule default, or empty.</summary>
    public static string EffectiveModule(NamingRule rule, NamingContext context)
        => rule.AllowModule ? Part(context.Module ?? (rule.ModuleByDefault ? rule.Role : "")) : "";

    public static string? Compose(NamingRule rule, NamingContext context)
    {
        var project = Part(context.Project);
        if (project.Length == 0) return null;
        if (rule.StartsWithLetter && !char.IsAsciiLetter(project[0])) project = "p" + project;
        var module = EffectiveModule(rule, context);
        if (module.Length > 0 && module == Part(rule.CodeParameter is null ? "" : context.Code)) module = ""; // code equal to the role: not repeated
        var environment = context.UseEnvironment ? Part(context.Environment) : "";
        var region = context.UseRegion ? RegionCode(context.Region) : "";
        var index = Part(context.Index);
        var code = rule.CodeParameter is null ? "" : Part(context.Code);
        // Off by default: a short stable hash of subscription, project and role, for names that must be unique across Azure (IoT Hub, DPS, Storage, Key Vault).
        var hash = context.UseHash ? Hash(context.SubscriptionId, project, rule.Role) : "";

        // The region is the first token to give way when the type allows few characters: better to drop it than to cut the project name below a readable length.
        foreach (var includeRegion in region.Length > 0 ? new[] { true, false } : new[] { false })
        {
            var tail = code + module + environment + (includeRegion ? region : "") + index + hash;
            var budget = rule.MaxLength - tail.Length;
            if (budget < Math.Min(project.Length, MinReadableProject) && includeRegion) continue;
            if (budget < 1) return null;
            var shortened = project.Length > budget ? project[..budget] : project;
            return shortened + tail;
        }
        return null;
    }

    private static string Hash(string subscriptionId, string project, string role)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{subscriptionId.Trim().ToLowerInvariant()}|{project}|{role}"));
        return Convert.ToHexString(bytes, 0, 2).ToLowerInvariant();
    }

    /// <summary>Checks a name against the Azure constraints of its type; null when valid or when no rule exists. Used as a warning, since existing resources keep their names.</summary>
    public static string? Validate(string procedureId, string parameterId, string name)
    {
        var rule = RuleFor(procedureId, parameterId);
        if (rule is null || string.IsNullOrWhiteSpace(name)) return null;
        if (name.Length < rule.MinLength || name.Length > rule.MaxLength)
            return $"Lunghezza {name.Length}: ammessi da {rule.MinLength} a {rule.MaxLength} caratteri.";
        var pattern = rule.Compact ? "^[a-z0-9]+$" : "^[a-z0-9-]+$";
        if (!Regex.IsMatch(name, pattern))
            return rule.Compact ? "Ammessi solo lettere minuscole e cifre, senza trattini." : "Ammessi solo lettere minuscole, cifre e trattini.";
        if (name.StartsWith('-') || name.EndsWith('-')) return "Il nome non può iniziare né finire con un trattino.";
        if (rule.StartsWithLetter && !char.IsAsciiLetter(name[0])) return "Il nome deve iniziare con una lettera.";
        return null;
    }

    // Three-character region codes keep names short. Unknown regions use their first three letters; a value that already is a code stays as is.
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

    /// <summary>Three-character code of an Azure region ("uksouth" or "UK South" -> "uks"); empty for an empty region.</summary>
    public static string RegionCode(string? region)
    {
        var normalized = Part(region);
        if (normalized.Length == 0) return "";
        if (RegionCodes.TryGetValue(normalized, out var code)) return code;
        return normalized.Length <= 3 ? normalized : normalized[..3];
    }

    private const int MinReadableProject = 8;

    // Lowercase letters and digits only: "UK South" -> "uksouth", "Demo Hub" -> "demohub".
    private static string Part(string? value) => Regex.Replace((value ?? "").Trim().ToLowerInvariant(), "[^a-z0-9]+", "");

    // Stable per (subscription, project, role): the same inputs always produce the same name, so reruns are idempotent.
}
