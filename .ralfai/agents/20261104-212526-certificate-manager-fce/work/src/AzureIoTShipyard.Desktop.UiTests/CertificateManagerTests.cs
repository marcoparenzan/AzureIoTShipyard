using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AzureIoTShipyard;
using AzureIoTShipyard.Desktop.Components;
using AzureIoTShipyard.Desktop.Core;
using Bunit;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed class CertificateManagerTests : TestContext
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "shipyard-cert-ui-" + Guid.NewGuid().ToString("N"));
    private readonly FakeService desktop;
    private readonly ProjectCertificateService certificates;
    public CertificateManagerTests()
    {
        desktop = new(root);
        Directory.CreateDirectory(desktop.CurrentProject.Path);
        certificates = new(root);
        Services.AddSingleton<IDesktopService>(desktop);
        Services.AddSingleton(certificates);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }
    private static byte[] Certificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=UI public certificate", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-5), DateTimeOffset.UtcNow.AddDays(-1));
        return cert.RawData;
    }

    [Fact]
    public async Task RendersSearchableMetadataAndProtectedPfxWithoutPasswordOrDelete()
    {
        var imported = await certificates.ImportAsync(desktop.CurrentProject, "public.cer", new MemoryStream(Certificate()));
        File.WriteAllText(Path.Combine(desktop.CurrentProject.Path, "certificates", "legacy.pfx"), "do not parse");
        var view = RenderComponent<CertificateManager>();
        Assert.Contains("UI public certificate", view.Markup);
        Assert.Contains("Expired", view.Markup);
        Assert.Contains(imported.ThumbprintSha256!, view.Markup);
        Assert.Contains("Protected / not parsed", view.Markup);
        Assert.Empty(view.FindAll("input[type=password]"));
        Assert.DoesNotContain(view.FindAll("button"), button => button.TextContent.Contains("Delete"));
        view.Find("input[aria-label='Search certificates']").Input("legacy");
        Assert.Contains("legacy.pfx", view.Markup);
        Assert.DoesNotContain("UI public certificate", view.Markup);
        view.Find("input[aria-label='Search certificates']").Input(imported.ThumbprintSha256!);
        Assert.Contains("UI public certificate", view.Markup);
        Assert.DoesNotContain("legacy.pfx", view.Markup);
    }

    [Fact]
    public void ImportsPublicCertificateAndNotifiesParent()
    {
        var changed = 0;
        var view = RenderComponent<CertificateManager>(p => p.Add(c => c.Changed, () => changed++));
        view.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromBinary(Certificate(), "public.crt"));
        view.WaitForAssertion(() => Assert.Equal(1, changed));
        Assert.Single(certificates.List(desktop.CurrentProject));
        Assert.Contains("Public certificate imported", view.Markup);
    }

    [Fact]
    public void RejectsPrivateKeyAndSurfacesErrorWithoutPersisting()
    {
        using var key = RSA.Create(2048);
        var view = RenderComponent<CertificateManager>();
        view.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText(key.ExportPkcs8PrivateKeyPem(), "private.pem"));
        view.WaitForAssertion(() => Assert.Contains("Private key", view.Find("[role=alert]").TextContent));
        Assert.Empty(certificates.List(desktop.CurrentProject));
    }

    [Fact]
    public void ProjectRerenderClearsPriorMetadataAndReportsInvalidProject()
    {
        File.WriteAllText(CreateInventoryPath("legacy.pfx"), "protected");
        var view = RenderComponent<CertificateManager>();
        Assert.Contains("legacy.pfx", view.Markup);
        desktop.CurrentProject = new("two", Path.Combine(root, "projects", "two"));
        Directory.CreateDirectory(desktop.CurrentProject.Path);
        view.SetParametersAndRender();
        Assert.DoesNotContain("legacy.pfx", view.Markup);
        Assert.Contains("No certificates", view.Markup);
        desktop.CurrentProject = new("outside", root);
        view.SetParametersAndRender();
        Assert.Contains("direct existing project", view.Find("[role=alert]").TextContent);
    }

    private string CreateInventoryPath(string name)
    {
        var directory = Path.Combine(desktop.CurrentProject.Path, "certificates");
        Directory.CreateDirectory(directory); return Path.Combine(directory, name);
    }
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(root)) Directory.Delete(root, true);
    }

    private sealed class FakeService(string root) : IDesktopService
    {
        public string ConfigurationRoot => root;
        public ProjectInfo CurrentProject { get; set; } = new("one", Path.Combine(root, "projects", "one"));
        public IReadOnlyList<ProjectInfo> Projects => [CurrentProject];
        public IReadOnlyList<ProcedureManifest> Procedures => [];
        public ProjectInfo CreateProject(string name) => throw new NotSupportedException();
        public void SelectProject(string name) => throw new NotSupportedException();
        public Dictionary<string, string> LoadValues(ProcedureManifest procedure) => [];
        public void SaveValues(ProcedureManifest procedure, IReadOnlyDictionary<string, string> values) { }
        public IReadOnlyList<ProcedureStep> ExpandSteps(ProcedureManifest procedure, IEnumerable<string> ids) => [];
        public Task<IReadOnlyList<ResourceChoice>> BrowseAsync(string kind, IReadOnlyDictionary<string, string> values, Action<string> log, CancellationToken token) => throw new NotSupportedException();
        public Task<int> ExecuteAsync(ProcedureManifest procedure, IReadOnlyList<ProcedureStep> steps, IReadOnlyDictionary<string, string> values, bool dryRun, Action<string> log, CancellationToken token) => throw new NotSupportedException();
        public string ExportManualScript(ProcedureManifest procedure, IReadOnlyList<ProcedureStep> steps, IReadOnlyDictionary<string, string> values) => "";
    }
}
