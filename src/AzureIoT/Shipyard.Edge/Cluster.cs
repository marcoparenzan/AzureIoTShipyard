using System.Text.Json;
using k8s;
using k8s.Models;

namespace Shipyard.Edge;

/// <summary>What the operations read from, and change in, the Kubernetes cluster.</summary>
public interface IEdgeCluster
{
    /// <summary>Ready nodes and all nodes.</summary>
    Task<(int Ready, int Total)> NodesAsync(CancellationToken cancellationToken);

    /// <summary>One line: pods ready and the namespaces still starting.</summary>
    Task<string> PodSummaryAsync(CancellationToken cancellationToken);

    /// <summary>An annotation of a namespace, or null.</summary>
    Task<string?> NamespaceAnnotationAsync(string name, string key, CancellationToken cancellationToken);

    /// <summary>Removes annotations from a namespace.</summary>
    Task RemoveNamespaceAnnotationsAsync(string name, IReadOnlyCollection<string> keys, CancellationToken cancellationToken);
}

/// <summary>The cluster of a kubeconfig file, through the Kubernetes API (no kubectl).</summary>
public sealed class KubeCluster(string kubeconfig) : IEdgeCluster
{
    private Kubernetes Client() => new(KubernetesClientConfiguration.BuildConfigFromConfigFile(kubeconfig));

    /// <inheritdoc />
    public async Task<(int Ready, int Total)> NodesAsync(CancellationToken cancellationToken)
    {
        using var client = Client();
        var nodes = await client.CoreV1.ListNodeAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        return (nodes.Items.Count(n => n.Status?.Conditions?.Any(c => c.Type == "Ready" && c.Status == "True") == true), nodes.Items.Count);
    }

    /// <inheritdoc />
    public async Task<string> PodSummaryAsync(CancellationToken cancellationToken)
    {
        using var client = Client();
        var pods = await client.CoreV1.ListPodForAllNamespacesAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        var waiting = pods.Items.Where(p => !IsDone(p)).GroupBy(p => p.Metadata.NamespaceProperty).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Key}({g.Count()})").ToList();
        var line = $"pods ready {pods.Items.Count(IsDone)}/{pods.Items.Count}";
        return waiting.Count == 0 ? line : line + " - starting: " + string.Join(", ", waiting);

        static bool IsDone(V1Pod p) => p.Status?.Phase == "Succeeded"
            || (p.Status?.Phase == "Running" && p.Status.ContainerStatuses?.All(c => c.Ready) == true);
    }

    /// <inheritdoc />
    public async Task<string?> NamespaceAnnotationAsync(string name, string key, CancellationToken cancellationToken)
    {
        using var client = Client();
        var all = await client.CoreV1.ListNamespaceAsync(fieldSelector: "metadata.name=" + name, cancellationToken: cancellationToken).ConfigureAwait(false);
        return all.Items.FirstOrDefault()?.Metadata.Annotations?.TryGetValue(key, out var value) == true ? value : null;
    }

    /// <inheritdoc />
    public async Task RemoveNamespaceAnnotationsAsync(string name, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        using var client = Client();
        // A null value in a merge patch removes the key.
        var patch = JsonSerializer.Serialize(new { metadata = new { annotations = keys.ToDictionary(k => k, _ => (string?)null) } });
        await client.CoreV1.PatchNamespaceAsync(new V1Patch(patch, V1Patch.PatchType.MergePatch), name, cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
