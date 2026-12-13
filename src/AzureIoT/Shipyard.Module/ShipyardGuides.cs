using DotNetAzureHarness.Operations;

namespace Shipyard.Module;

/// <summary>The guidance of the operations of Shipyard, written in <c>docs/GUIDE.md</c> and carried in this assembly.</summary>
public static class ShipyardGuides
{
    /// <summary>Reads it.</summary>
    public static MarkdownGuides Load()
    {
        using var stream = typeof(ShipyardGuides).Assembly.GetManifestResourceStream("GUIDE.md")
                           ?? throw new InvalidOperationException("GUIDE.md is not in the assembly.");
        using var reader = new StreamReader(stream);
        return new MarkdownGuides(reader.ReadToEnd());
    }
}
