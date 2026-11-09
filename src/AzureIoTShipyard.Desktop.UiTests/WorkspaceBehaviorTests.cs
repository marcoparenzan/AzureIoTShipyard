using AngleSharp.Dom;
using AzureIoTShipyard;
using AzureIoTShipyard.Desktop.Core;
using AzureIoTShipyard.Desktop.Components;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed class WorkspaceBehaviorTests : TestContext
{
    readonly TestService service = new();
    readonly TestInventory inventory = new();
    bool leaveStart = true;
    IRenderedComponent<Workspace> Render()
    {
        Services.AddSingleton<IDesktopService>(service);
        Services.AddSingleton<IResourceInventory>(inventory);
        var view = RenderComponent<Workspace>();
        if (leaveStart) Button(view, "Vai alle procedure →").Click(); // the app opens on the Azure resources overview
        return view;
    }
    static IElement Button(IRenderedComponent<Workspace> view, string text) => view.FindAll("button").Single(b => b.TextContent.Trim() == text);
    static IElement Field(IRenderedComponent<Workspace> view, string label) => view.Find($"[aria-label='{label}']");
    static string Value(IRenderedComponent<Workspace> view, string label) => Field(view, label).GetAttribute("value") ?? "";
    static void OpenContext(IRenderedComponent<Workspace> view) => Button(view, "Modifica contesto…").Click();

    [Theory]
    [InlineData("Salva e continua", true)]
    [InlineData("Scarta e continua", false)]
    public void DirtyProjectGuardPreservesDestination(string resolution, bool saved)
    {
        var view = Render();
        Field(view, "Hub").Change("changed-hub");
        Field(view, "Progetto corrente").Change("Second project");
        Assert.Equal("Test project", service.CurrentProject.Name);
        Assert.Contains("Progetto: Second project", view.Markup);
        Button(view, resolution).Click();
        Assert.Equal("Second project", service.CurrentProject.Name);
        Assert.Equal(saved, service.SavedValues is not null);
        if (saved) Assert.Equal("changed-hub", service.SavedValues!["hubName"]);
        Assert.Equal("Second project", inventory.LastLoadedProject!.Name);
    }

    [Fact]
    public void NameFieldsShowAComposedSuggestionThatCanBeAppliedAndWarnOnInvalidNames()
    {
        var view = Render();
        // <project><module><env><region>: the project is the open one, the environment (dev by default) and the region come from the context/form,
        // and the hub is a collision-prone type, so its module is on by default. The preview is always shown, whatever the field holds.
        Assert.Contains("Anteprima nome:", view.Markup);
        Assert.Contains("testprojecthubdevweu", view.Markup);
        Assert.Equal("hub", Value(view, "Modulo di Hub"));
        Assert.Equal("true", Field(view, "Modulo nel nome di Hub").HasAttribute("checked").ToString().ToLowerInvariant());

        // The module is optional: switching it off, or changing it, changes the preview only.
        Field(view, "Modulo nel nome di Hub").Change(false);
        Assert.DoesNotMatch("testprojecthubdevweu", view.Markup);
        Assert.Contains("testprojectdevweu", view.Markup);
        Field(view, "Modulo di Hub").Change("Edge 1");
        Assert.Contains("testprojectedge1devweu", view.Markup);

        // "Usa" freezes the preview into the overwrite field.
        Button(view, "Usa").Click();
        Assert.StartsWith("testprojectedge1devweu", Value(view, "Hub"));
        Assert.Empty(view.FindAll("button[aria-label='Usa anteprima di Hub']"));

        Field(view, "Hub").Change("Bad_Name");
        Assert.Contains("Attenzione:", view.Markup);
    }

    [Fact]
    public void EmptyFieldsShowTheirInheritedOrDefaultValueAsAHint()
    {
        service.Initial.Remove("region");
        service.SetProjectRegion("uksouth");
        var view = Render();
        Assert.Equal("", Value(view, "Region"));
        Assert.Equal("uksouth", Field(view, "Region").GetAttribute("placeholder")); // the empty region inherits the project region
        Assert.Equal("opzionale", Field(view, "Password").GetAttribute("placeholder"));
    }

    [Fact]
    public void APreviewThatEqualsAnExistingProjectResourceIsReportedAsACollision()
    {
        service.Initial.Remove("hubName");
        var name = ResourceNaming.Suggest("p", "hubName", new NamingContext("Test project", "westeurope", "subscription", "", "dev"))!;
        inventory.Items.Add(new("k1", "azureIotHub", name, "/subscriptions/s/resourceGroups/rg/providers/Microsoft.Devices/IotHubs/" + name, "", DateTimeOffset.UtcNow));
        var view = Render();
        Assert.Contains("Collisione:", view.Markup);
        Field(view, "Modulo nel nome di Hub").Change(false); // another module, another name
        Assert.DoesNotContain("Collisione:", view.Markup);
    }

    [Fact]
    public void ProjectNameIsOnlySentToProceduresThatDeclareIt()
    {
        // Certificates and the device procedures have no projectName parameter: sending it makes the service fail with "Parametro sconosciuto".
        var view = Render();
        Button(view, "Dry run").Click();
        Assert.NotNull(service.ExecutionValues);
        Assert.DoesNotContain("projectName", service.ExecutionValues!.Keys);
    }

    [Fact]
    public void EmptyNamesRunWithTheirPreviewAndTheProjectNameIsNeverAskedInTheForm()
    {
        service.Initial.Remove("hubName");
        service.Catalog[0].Parameters.Add(new ProcedureParameter { Id = "projectName", Label = "Nome progetto", EnvironmentVariable = "SHIPYARD_PROJECT_NAME" });
        var view = Render();
        Assert.Empty(view.FindAll("[aria-label='Nome progetto']"));
        Button(view, "Dry run").Click(); // the preview is the value that runs, even though the form field is empty
        Assert.Equal("", Value(view, "Hub"));
        Assert.Equal("testprojecthubdevweu", service.ExecutionValues!["hubName"]);
        Assert.Equal("Test project", service.ExecutionValues["projectName"]);
        // The built default is also the placeholder of the empty field: visible as a hint, not stored as a value.
        Assert.Equal("testprojecthubdevweu", Field(view, "Hub").GetAttribute("placeholder"));
    }


    [Fact]
    public void TopBarsAreReadOnlyAndEditingHappensInDialogs()
    {
        var view = Render();
        // The context bar only shows values: no inputs, no dialog until requested.
        Assert.Empty(view.FindAll("[aria-label='Contesto Azure del progetto'] input, [aria-label='Contesto Azure del progetto'] select"));
        Assert.Empty(view.FindAll("[aria-label=\"Nuovo progetto\"], [aria-label=\"Tenant del progetto\"]"));
        Assert.Contains("tenant", view.Find("[aria-label='Contesto Azure del progetto']").TextContent);

        OpenContext(view);
        Assert.NotNull(Field(view, "Tenant del progetto"));
        Button(view, "Chiudi").Click();
        Assert.Empty(view.FindAll("[role=dialog]"));

        Button(view, "Nuovo progetto…").Click();
        Assert.NotNull(Field(view, "Nome del nuovo progetto"));
        view.Find("[role=dialog] button.bg-slate-800").Click();
        Assert.Empty(view.FindAll("[role=dialog]"));
    }

    [Fact]
    public void ProjectRegionOffersAListNormalizesTypedValuesAndCanBeBrowsed()
    {
        var view = Render();
        OpenContext(view);
        // Selectable: the field is bound to a datalist of common Azure regions.
        Assert.Equal("azure-regions", Field(view, "Region del progetto").GetAttribute("list"));
        Assert.Contains(view.FindAll("#azure-regions option"), o => o.GetAttribute("value") == "westeurope" && o.TextContent == "West Europe");

        // A hand-typed display name becomes the ARM name.
        Field(view, "Region del progetto").Change("UK South");
        Assert.Equal("uksouth", service.ProjectRegion);
        Assert.Equal("uksouth", Value(view, "Region del progetto"));

        // "Sfoglia" asks Azure for the regions of the subscription and applies the chosen one.
        Field(view, "Sfoglia region del progetto").Click();
        view.WaitForAssertion(() => Assert.Equal("azureLocation", service.BrowseKind));
        view.WaitForAssertion(() => view.Find("[role=dialog] button.block").Click());
        Assert.Equal("found-value", service.ProjectRegion);
        Assert.Empty(view.FindAll("[aria-label=\"Browser risorse\"]")); // the browser closes, the context dialog stays open

        // An empty value removes the project region.
        Field(view, "Region del progetto").Change("");
        Assert.Equal("", service.ProjectRegion);
    }

    [Fact]
    public void ProjectContextBarOwnsTenantSubscriptionAndEnvironmentAndHidesThemFromTheForm()
    {
        var view = Render();
        OpenContext(view);
        Assert.Empty(view.FindAll("[aria-label=Tenant]")); // not repeated in the operation form
        Assert.Empty(view.FindAll("[aria-label=Subscription]"));
        Assert.Equal("tenant", Value(view, "Tenant del progetto"));
        Assert.Equal("subscription", Value(view, "Subscription del progetto"));

        // A new tenant invalidates the subscription, at project level and in the open form.
        Field(view, "Tenant del progetto").Change("other-tenant");
        Assert.Equal("other-tenant", service.ProjectContext.Tenant);
        Assert.Equal("", service.ProjectContext.Subscription);
        Assert.Equal("", Value(view, "Subscription del progetto"));
        Assert.Contains("ora seleziona la subscription", view.Markup);

        // Region and subscription browsing wait for the context they depend on, with a clear message.
        Field(view, "Sfoglia region del progetto").Click();
        Assert.Null(service.BrowseKind);
        Assert.Contains("Seleziona prima tenant e subscription", view.Markup);
        Field(view, "Subscription del progetto").Change("sub-2");
        Assert.Equal("sub-2", service.ProjectContext.Subscription);

        // Environment: dev is the default, custom asks for a key, any other value drops the key.
        Assert.Equal("dev", Field(view, "Ambiente del progetto").GetAttribute("value"));
        Field(view, "Ambiente del progetto").Change("custom");
        Field(view, "Chiave ambiente del progetto").Change("lab");
        Assert.Equal(new ProjectContext("other-tenant", "sub-2", "custom", "lab"), service.ProjectContext);
        Field(view, "Ambiente del progetto").Change("prod");
        Assert.Equal("", service.ProjectContext.EnvironmentKey);
        Assert.Empty(view.FindAll("[aria-label=\"Chiave ambiente del progetto\"]"));
    }

    [Fact]
    public void DeduceFromTagsFillsOnlyEmptyFieldsWithASingleCandidateAndNeverGuesses()
    {
        const string hubType = "Microsoft.Devices/IotHubs";
        string Hub(string name, string env, string region = "westeurope") => $"/subscriptions/s/resourceGroups/rg-{name}/providers/{hubType}/{name}";
        service.BrowseResult =
        [
            new("hub-dev", Hub("hub-dev", "dev"), $"{hubType} · westeurope · hub · dev · westeurope"),
            new("hub-prod", Hub("hub-prod", "prod"), $"{hubType} · westeurope · hub · prod · westeurope") // other environment: excluded
        ];
        var view = Render();
        Field(view, "Hub").Change("");
        Button(view, "Deduci dai tag").Click();
        view.WaitForAssertion(() => Assert.Equal("hub-dev", Value(view, "Hub")));
        Assert.Equal("azureTagged", service.BrowseKind);
        Assert.Equal("Test project", service.BrowseValues!["__project"]);
        Assert.Contains("Dedotti dai tag: Hub", view.Markup);
        // A value already typed is never overwritten.
        Field(view, "Hub").Change("typed-by-hand");
        Button(view, "Deduci dai tag").Click();
        view.WaitForAssertion(() => Assert.Contains("Nessun campo dedotto", view.Markup));
        Assert.Equal("typed-by-hand", Value(view, "Hub"));
        // Two candidates in the same environment: nothing is guessed.
        service.BrowseResult = [new("a", Hub("a", "dev"), $"{hubType} · westeurope · hub · dev · westeurope"), new("b", Hub("b", "dev"), $"{hubType} · westeurope · hub · dev · westeurope")];
        Field(view, "Hub").Change("");
        Button(view, "Deduci dai tag").Click();
        view.WaitForAssertion(() => Assert.Contains("più candidati", view.Markup));
        Assert.Equal("", Value(view, "Hub"));
    }

    [Fact]
    public void DeduceMatchesProjectAndTypeInAnyRegionAndUsesTheRegionOnlyToBreakTies()
    {
        // AIO in westeurope uses the project's ADR resources in uksouth: the region is not a filter.
        const string hubType = "Microsoft.Devices/IotHubs";
        string Hub(string name) => $"/subscriptions/s/resourceGroups/rg-{name}/providers/{hubType}/{name}";
        service.BrowseResult = [new("hub-uks", Hub("hub-uks"), $"{hubType} · uksouth · hub · dev · uksouth")];
        var view = Render();
        Field(view, "Region").Change("westeurope");
        Field(view, "Hub").Change("");
        Button(view, "Deduci dai tag").Click();
        view.WaitForAssertion(() => Assert.Equal("hub-uks", Value(view, "Hub")));
        // Two candidates: the one in the form's region wins.
        service.BrowseResult = [new("hub-uks", Hub("hub-uks"), $"{hubType} · uksouth · hub · dev · uksouth"), new("hub-weu", Hub("hub-weu"), $"{hubType} · westeurope · hub · dev · westeurope")];
        Field(view, "Hub").Change("");
        Button(view, "Deduci dai tag").Click();
        view.WaitForAssertion(() => Assert.Equal("hub-weu", Value(view, "Hub")));
    }

    [Fact]
    public void DeduceFindsTheResourceGroupOfTheVNetFromItsCodeTag()
    {
        const string groupType = "Microsoft.Resources/resourceGroups";
        var procedure = service.Catalog[0];
        procedure.Parameters.Add(new ProcedureParameter { Id = "vnetCode", Label = "Codice VNet", EnvironmentVariable = "VNETCODE", Required = false });
        procedure.Parameters.Add(new ProcedureParameter { Id = "networkResourceGroup", Label = "Resource group VNet", EnvironmentVariable = "NETRG", Browse = "azureResourceGroup", Required = false });
        procedure.Steps[0].Parameters.AddRange(["vnetCode", "networkResourceGroup"]);
        service.BrowseResult =
        [
            new("thing26hubdevuks", "/subscriptions/s/resourceGroups/thing26hubdevuks", $"{groupType} · westeurope ·  · dev · westeurope · hub"),
            new("thing26labdevuks", "/subscriptions/s/resourceGroups/thing26labdevuks", $"{groupType} · westeurope ·  · dev · westeurope · lab")
        ];
        var view = Render();
        // With a code the group with that code tag is the candidate...
        Field(view, "Codice VNet").Change("lab");
        Button(view, "Deduci dai tag").Click();
        view.WaitForAssertion(() => Assert.Equal("thing26labdevuks", Value(view, "Resource group VNet")));
        // ...and without a code both groups qualify, so nothing is guessed.
        Field(view, "Resource group VNet").Change("");
        Field(view, "Codice VNet").Change("");
        Button(view, "Deduci dai tag").Click();
        view.WaitForAssertion(() => Assert.Equal("", Value(view, "Resource group VNet")));
    }

    [Fact]
    public void TheVmSizeAndImageAreBrowsedWithAMultiWordSearchAndSurviveAContextChange()
    {
        var procedure = service.Catalog[0];
        procedure.Parameters.Add(new ProcedureParameter { Id = "vmSize", Label = "Dimensione VM", EnvironmentVariable = "VMSIZE", Browse = "azureVmSize", Required = false });
        procedure.Parameters.Add(new ProcedureParameter { Id = "vmImage", Label = "Immagine VM", EnvironmentVariable = "VMIMAGE", Browse = "azureVmImage", Required = false });
        procedure.Steps[0].Parameters.AddRange(["vmSize", "vmImage"]);
        service.BrowseByKind["azureVmSize"] = [new("Standard_B2ats_v2", "Standard_B2ats_v2", "2 vCPU · 1 GB · Linux 0.0095 EUR/h · Windows 0.0178 EUR/h"), new("Standard_D4s_v5", "Standard_D4s_v5", "4 vCPU · 16 GB · Linux 0.1993 EUR/h")];
        service.BrowseByKind["azureVmImage"] = [new("MicrosoftWindowsDesktop:windows-11:win11-24h2-pro:latest", "MicrosoftWindowsDesktop:windows-11:win11-24h2-pro:latest", "Windows · Windows 11 · win11-24h2-pro"), new("Canonical:ubuntu-24_04-lts:server:latest", "Canonical:ubuntu-24_04-lts:server:latest", "Linux · ubuntu-24_04-lts · server")];
        var view = Render();
        view.Find("[aria-label=\"Dimensione VM\"]").ParentElement!.QuerySelector("button")!.Click();
        view.WaitForAssertion(() => Assert.Equal("azureVmSize", service.BrowseKind));
        view.Find("[aria-label=\"Cerca risorse\"]").Input("v5 d4"); // every word, any order
        Assert.Single(view.FindAll("article"));
        view.Find("article button").Click();
        Assert.Equal("Standard_D4s_v5", Value(view, "Dimensione VM"));
        // The images: the search finds the family by its friendly name.
        view.Find("[aria-label=\"Immagine VM\"]").ParentElement!.QuerySelector("button")!.Click();
        view.WaitForAssertion(() => Assert.Equal("azureVmImage", service.BrowseKind));
        view.Find("[aria-label=\"Cerca risorse\"]").Input("windows 11");
        Assert.Single(view.FindAll("article"));
        view.Find("article button").Click();
        Assert.Equal("MicrosoftWindowsDesktop:windows-11:win11-24h2-pro:latest", Value(view, "Immagine VM"));
        // Size and image are not Azure resources of the subscription: a context change never clears them.
        OpenContext(view);
        Field(view, "Subscription del progetto").Change("sub-2");
        Assert.Equal("Standard_D4s_v5", Value(view, "Dimensione VM"));
    }

    [Fact]
    public void TheShortComputerNameStartsWithoutEnvironmentAndRegion()
    {
        var procedure = service.Catalog[0];
        procedure.Parameters.Add(new ProcedureParameter { Id = "vmCode", Label = "Codice VM", EnvironmentVariable = "VMCODE", Required = false });
        procedure.Parameters.Add(new ProcedureParameter { Id = "vmName", Label = "Nome VM", EnvironmentVariable = "VMNAME", Required = false });
        procedure.Parameters.Add(new ProcedureParameter { Id = "computerName", Label = "Nome computer", EnvironmentVariable = "CNAME", Required = false });
        procedure.Steps[0].Parameters.AddRange(["vmCode", "vmName", "computerName"]);
        var view = Render();
        Field(view, "Codice VM").Change("devices");
        // The complete VM name keeps environment and region; the short one is project + code, at most 15 characters, and has no switches.
        var shortName = view.Find("[aria-label=\"Nome computer\"]").GetAttribute("placeholder")!;
        var fullName = view.Find("[aria-label=\"Nome VM\"]").GetAttribute("placeholder")!;
        Assert.True(shortName.Length <= 15, shortName);
        Assert.Equal("testprojdevices", shortName); // the project gives way, no environment, no region
        Assert.True(fullName.EndsWith("devicesdev" + "uks", StringComparison.OrdinalIgnoreCase) || fullName.Contains("devices"), fullName);
        Assert.NotEqual(fullName, shortName);
        Assert.Empty(view.FindAll("[aria-label=\"Ambiente nel nome di Nome computer\"]"));
        Assert.Empty(view.FindAll("[aria-label=\"Region nel nome di Nome computer\"]"));
        Assert.Empty(view.FindAll("[aria-label=\"Hash nel nome di Nome computer\"]"));
        Assert.NotEmpty(view.FindAll("[aria-label=\"Ambiente nel nome di Nome VM\"]"));
    }

    [Fact]
    public void TheWslDistributionIsPickedFromTheListWithoutAnAzureResourceGroupFilter()
    {
        var procedure = service.Catalog[0];
        procedure.Parameters.Add(new ProcedureParameter { Id = "wslDistro", Label = "Distribuzione WSL", EnvironmentVariable = "WSL", Browse = "wslDistribution", Default = "Ubuntu-26.04" });
        procedure.Parameters.Add(new ProcedureParameter { Id = "resourceGroup", Label = "Resource group", EnvironmentVariable = "RG", Required = false });
        procedure.Steps[0].Parameters.AddRange(["wslDistro", "resourceGroup"]);
        service.BrowseByKind["wslDistribution"] = [new("Ubuntu-24.04", "Ubuntu-24.04", "installata"), new("Ubuntu-26.04", "Ubuntu-26.04", "Ubuntu 26.04 LTS · da installare")];
        var view = Render();
        Assert.Equal("Ubuntu-26.04", Value(view, "Distribuzione WSL")); // the default
        Field(view, "Resource group").Change("some-rg");
        view.Find("[aria-label=\"Distribuzione WSL\"]").ParentElement!.QuerySelector("button")!.Click();
        view.WaitForAssertion(() => Assert.Equal("wslDistribution", service.BrowseKind));
        Assert.DoesNotContain("Cerca in tutti i resource group", view.Markup); // a local list, not a resource of a group
        view.FindAll("article button").Single(b => b.TextContent.Contains("Ubuntu-24.04")).Click();
        Assert.Equal("Ubuntu-24.04", Value(view, "Distribuzione WSL"));
    }

    [Fact]
    public void TheSubnetNameIsProposedFromTheChosenSpace()
    {
        var procedure = service.Catalog[0];
        procedure.Parameters.Add(new ProcedureParameter { Id = "vmSubnet", Label = "Subnet della VM", EnvironmentVariable = "VMSUBNET", Choices = ["services", "aks", "dns", "spare-5.0/24"], Default = "services" });
        procedure.Parameters.Add(new ProcedureParameter { Id = "vmSubnetName", Label = "Nome della subnet", EnvironmentVariable = "VMSUBNETNAME", Required = false });
        procedure.Parameters.Add(new ProcedureParameter { Id = "vmName", Label = "Nome VM", EnvironmentVariable = "VMNAME", Required = false });
        procedure.Steps[0].Parameters.AddRange(["vmSubnet", "vmSubnetName", "vmName"]);
        var view = Render();
        string Placeholder() => view.Find("[aria-label=\"Nome della subnet\"]").GetAttribute("placeholder")!;
        Assert.Equal("services", Placeholder());
        Field(view, "Subnet della VM").Change("aks");
        Assert.Equal("aks", Placeholder());
        // A spare takes the name of the VM (the composed one while the field is empty).
        Field(view, "Subnet della VM").Change("spare-5.0/24");
        Field(view, "Nome VM").Change("web01");
        Assert.Equal("web01", Placeholder());
    }

    [Fact]
    public void TheVNetBlockFollowsTheEnvironmentUntilTheUserPicksOne()
    {
        var procedure = service.Catalog[0];
        procedure.Parameters.Add(new ProcedureParameter { Id = "addressBlock", Label = "Blocco /21", EnvironmentVariable = "BLOCK", Choices = ["auto", "0", "8", "16", "24"], Default = "auto" });
        procedure.Steps[0].Parameters.Add("addressBlock");
        var view = Render();
        OpenContext(view);
        Assert.Equal("0", Value(view, "Blocco /21")); // dev
        Field(view, "Ambiente del progetto").Change("prod");
        Assert.Equal("16", Value(view, "Blocco /21"));
        Field(view, "Ambiente del progetto").Change("stage");
        Assert.Equal("24", Value(view, "Blocco /21"));
        Field(view, "Ambiente del progetto").Change("none"); // no block of its own: the user chooses
        Assert.Equal("auto", Value(view, "Blocco /21"));
        // A block picked by hand is kept when the environment changes.
        Field(view, "Blocco /21").Change("8");
        Field(view, "Ambiente del progetto").Change("prod");
        Assert.Equal("8", Value(view, "Blocco /21"));
    }

    [Fact]
    public void DeduceReplacesAnEnrollmentGroupThatNoLongerExistsWithTheOnlyOneOfTheDps()
    {
        var procedure = service.Catalog[0];
        procedure.Parameters.Add(new ProcedureParameter { Id = "dpsName", Label = "DPS", EnvironmentVariable = "DPS", Browse = "azureDps" });
        procedure.Parameters.Add(new ProcedureParameter { Id = "enrollmentId", Label = "Enrollment group", EnvironmentVariable = "ENR", Browse = "azureDpsEnrollmentGroup" });
        procedure.Steps[0].Parameters.AddRange(["dpsName", "enrollmentId"]);
        service.Initial["dpsName"] = "dps1"; service.Initial["enrollmentId"] = "group0001"; // a leftover value saved by an earlier test
        service.BrowseResult = [];
        service.BrowseByKind["azureDpsEnrollmentGroup"] = [new("thing26enrolldevuks", "thing26enrolldevuks", "dps1")];
        var view = Render();
        Button(view, "Deduci dai tag").Click();
        view.WaitForAssertion(() => Assert.Equal("thing26enrolldevuks", Value(view, "Enrollment group")));
        Assert.Contains("«group0001» non esiste", view.Markup);
        Assert.Equal("dps1", service.BrowseValues!["dpsName"]);
        // Several groups: never guessed.
        service.Initial["enrollmentId"] = "x"; Field(view, "Enrollment group").Change("group0001");
        service.BrowseByKind["azureDpsEnrollmentGroup"] = [new("a", "a"), new("b", "b")];
        Button(view, "Deduci dai tag").Click();
        view.WaitForAssertion(() => Assert.Contains("più enrollment group", view.Markup));
        Assert.Equal("group0001", Value(view, "Enrollment group"));
    }

    [Fact]
    public void EachNameCanSwitchEnvironmentRegionAndHashIndependently()
    {
        var view = Render();
        Assert.True(Field(view, "Ambiente nel nome di Hub").HasAttribute("checked"));
        Assert.True(Field(view, "Region nel nome di Hub").HasAttribute("checked"));
        Assert.False(Field(view, "Hash nel nome di Hub").HasAttribute("checked")); // the hash is normally off
        Assert.Matches("^testprojecthubdevweu$", Field(view, "Hub").GetAttribute("placeholder"));
        Field(view, "Region nel nome di Hub").Change(false);
        Assert.Equal("testprojecthubdev", Field(view, "Hub").GetAttribute("placeholder"));
        Field(view, "Ambiente nel nome di Hub").Change(false);
        Assert.Equal("testprojecthub", Field(view, "Hub").GetAttribute("placeholder"));
        Field(view, "Hash nel nome di Hub").Change(true);
        Assert.Matches("^testprojecthub[0-9a-f]{4}$", Field(view, "Hub").GetAttribute("placeholder"));
        Field(view, "Hub").Change(""); // an empty field runs with its preview
        Button(view, "Dry run").Click();
        Assert.Matches("^testprojecthub[0-9a-f]{4}$", service.ExecutionValues!["hubName"]);
    }

    [Fact]
    public void EnvironmentNoneRemovesTheTokenFromNamesAndIsPassedToScripts()
    {
        var procedure = service.Catalog[0];
        procedure.Parameters.Add(new ProcedureParameter { Id = "vnetName", Label = "Nome VNet", EnvironmentVariable = "VNETNAME", Required = false });
        procedure.Steps[0].Parameters.Add("vnetName");
        var view = Render();
        Assert.Contains("testprojectvnetdevweu", view.Markup);
        OpenContext(view);
        Assert.Contains(Field(view, "Ambiente del progetto").QuerySelectorAll("option"), o => o.GetAttribute("value") == "none" && o.TextContent == "nessuno");
        Field(view, "Ambiente del progetto").Change("none");
        Assert.Equal("none", service.ProjectContext.Environment);
        Assert.Contains("testprojectvnetweu", view.Markup); // <project><module><region>: no environment token
        Assert.DoesNotContain("testprojectvnetdevweu", view.Markup);
        Assert.Contains("nessuno", view.Find("[aria-label='Contesto Azure del progetto']").TextContent);
    }

    [Fact]
    public void ContextBarShowsTheNameOfTenantAndSubscriptionChosenWithBrowse()
    {
        var view = Render();
        OpenContext(view);
        Assert.Empty(view.FindAll("[aria-label='Contesto Azure del progetto'] span.text-sky-300")); // GUID typed or inherited: no name known

        Field(view, "Sfoglia tenant del progetto").Click();
        view.WaitForAssertion(() => view.Find("[role=dialog] button.block").Click());
        Assert.Equal("found-value", service.ProjectContext.Tenant);
        Assert.Equal("found-resource", service.ProjectContext.TenantName);
        Assert.Contains("found-resource", view.Find("[aria-label='Contesto Azure del progetto']").TextContent);
        Assert.Equal("", service.ProjectContext.Subscription); // the tenant changed: the subscription no longer applies

        Field(view, "Sfoglia subscription del progetto").Click();
        view.WaitForAssertion(() => view.Find("[role=dialog] button.block").Click());
        Assert.Equal("found-resource", service.ProjectContext.SubscriptionName);

        // Re-entering the same id keeps the name; typing a different GUID drops it because the name would be stale.
        Field(view, "Tenant del progetto").Change("found-value");
        Assert.Equal("found-resource", service.ProjectContext.TenantName);
        Field(view, "Subscription del progetto").Change("typed-by-hand");
        Assert.Equal("", service.ProjectContext.SubscriptionName);
        Assert.Equal("found-resource", service.ProjectContext.TenantName);
    }

    [Fact]
    public void AResourceGroupNeverOffersAModuleNorACollisionWarning()
    {
        var procedure = service.Catalog[0];
        procedure.Parameters.Add(new ProcedureParameter { Id = "adrResourceGroup", Label = "Resource group", EnvironmentVariable = "RG", Browse = "azureResourceGroup" });
        procedure.Steps[0].Parameters.Add("adrResourceGroup");
        inventory.Items.Add(new("rg-key", "azureResourceGroup", "testprojectdevweu", "testprojectdevweu", "", DateTimeOffset.UtcNow));
        var view = Render();
        Assert.Contains("Anteprima nome", view.Markup);
        Assert.Contains("testprojectdevweu", view.Markup); // <project><env><region>, no role
        Assert.DoesNotContain("Collisione", view.Markup); // reusing an existing resource group is normal
        Assert.Empty(view.FindAll("[aria-label='Modulo nel nome di Resource group']"));
        Assert.NotEmpty(view.FindAll("[aria-label='Modulo nel nome di Hub']")); // other names keep the module
    }
    [Fact]
    public void AnOperationThatLinksToAnExistingAdrNamespaceSaysSoAndShowsTheChoice()
    {
        var procedure = service.Catalog[0];
        procedure.Parameters.Add(new ProcedureParameter { Id = "namespaceName", Label = "Namespace ADR", EnvironmentVariable = "NS", Browse = "azureAdrNamespace" });
        procedure.Steps[0].Parameters.Add("namespaceName");
        var view = Render();
        var note = view.Find("[role=note][aria-label='Namespace ADR esistente']");
        Assert.Contains("non crea il namespace", note.TextContent);
        Assert.Contains("Nessun namespace scelto", note.TextContent);
        Field(view, "Namespace ADR").Change("ns-demo");
        note = view.Find("[role=note][aria-label='Namespace ADR esistente']");
        Assert.Contains("Namespace scelto: ns-demo", note.TextContent);
    }

    [Fact]
    public void OptionalResourceNamesLiveInACollapsibleSectionAndRequiredOnesStayInTheForm()
    {
        // An optional name with a naming rule (like the network resources) goes to the section; "Hub" is required and stays out of it.
        var procedure = service.Catalog[0];
        procedure.Parameters.Add(new ProcedureParameter { Id = "vnetName", Label = "Nome VNet", EnvironmentVariable = "VNETNAME", Required = false });
        procedure.Steps[0].Parameters.Add("vnetName");
        var view = Render();
        Assert.Contains("Nomi delle risorse (1)", view.Markup);
        // Open by default: module, preview and overwrite are always visible; the section can be collapsed.
        Assert.NotEmpty(view.FindAll("[aria-label='Nome VNet']"));
        Assert.NotEmpty(view.FindAll("[aria-label='Hub']"));
        Assert.Contains("testprojectvnetdevweu", view.Markup); // the module is on by default: <project><module><env><region>
        Assert.Equal("vnet", Value(view, "Modulo di Nome VNet"));

        // aria-expanded must be present with an explicit value: Blazor drops boolean false attributes, so it is written as a string.
        Assert.Equal("true", view.Find("button[aria-controls=resource-names]").GetAttribute("aria-expanded"));
        view.Find("button[aria-expanded][aria-controls=resource-names]").Click();
        Assert.Equal("false", view.Find("button[aria-controls=resource-names]").GetAttribute("aria-expanded"));
        Assert.Empty(view.FindAll("[aria-label='Nome VNet']"));
        view.Find("button[aria-controls=resource-names]").Click();

        // An invalid optional name is announced in the closed section header.
        Field(view, "Nome VNet").Change("Bad_Name");
        view.Find("button[aria-controls=resource-names]").Click();
        Assert.Contains("1 avvisi", view.Markup);
    }

    [Fact]
    public void SidebarCollapsesToANumberedRailThatStillSelectsProceduresAndIsPersisted()
    {
        var view = Render();
        Button(view, "« Nascondi").Click();
        Assert.True(service.Layout.SidebarCollapsed);
        Assert.Contains("w-14", view.Find("aside").ClassName);
        Assert.Empty(view.FindAll("[aria-label='Cerca procedure']")); // the search box is hidden while collapsed
        var rail = view.FindAll("aside button").Where(b => b.TextContent.Trim() is "1" or "2").ToList();
        Assert.Equal(2, rail.Count);
        Assert.Equal("Other procedure", rail[1].GetAttribute("aria-label"));
        rail[1].Click();
        Assert.Contains("Other procedure", view.Find("main h2").TextContent);
        view.Find("aside button[aria-label='Mostra elenco procedure']").Click();
        Assert.False(service.Layout.SidebarCollapsed);
        Assert.NotEmpty(view.FindAll("[aria-label='Cerca procedure']"));
    }

    [Fact]
    public void OutputOpensAsADialogWhileACommandRunsAndStaysUntilClosed()
    {
        service.Gate = new TaskCompletionSource<int>();
        var view = Render();
        Assert.Empty(view.FindAll("[role=dialog][aria-label=Output]"));
        Assert.Empty(view.FindAll("section[aria-label=Output]")); // no panel under the form any more
        Button(view, "Dry run").Click();
        var dialog = view.Find("[role=dialog][aria-label=Output]");
        Assert.Contains("in esecuzione", dialog.TextContent);
        Assert.Contains("running-line", dialog.TextContent);
        Assert.True(Button(view, "Chiudi").HasAttribute("disabled")); // cannot be closed while running
        service.Gate.SetResult(0);
        view.WaitForAssertion(() => Assert.False(Button(view, "Chiudi").HasAttribute("disabled")));
        Assert.Contains("running-line", view.Find("[role=dialog][aria-label=Output]").TextContent); // result stays visible
        Button(view, "Chiudi").Click();
        Assert.Empty(view.FindAll("[role=dialog][aria-label=Output]"));
        Button(view, "Output").Click(); // reopen to review
        Assert.Contains("running-line", view.Find("[role=dialog][aria-label=Output]").TextContent);
    }

    [Fact]
    public void CancelDirtySwitchKeepsValuesAndProcedure()
    {
        var view = Render();
        Field(view, "Hub").Change("changed-hub");
        view.FindAll("aside button").Single(b => b.TextContent.Contains("Other procedure")).Click();
        Assert.Contains("Destinazione: Other procedure", view.Markup);
        Button(view, "Annulla cambio").Click();
        Assert.Equal("changed-hub", Value(view, "Hub"));
        Assert.Contains("Test procedure", view.Find("main h2").TextContent);
        Assert.Empty(view.FindAll("[aria-label=\"Browser risorse\"]")); // the browser closes, the context dialog stays open
    }

    [Theory]
    [InlineData("Salva e continua", true)]
    [InlineData("Scarta e continua", false)]
    public void DirtyProcedureSwitchContinuesToRequestedProcedure(string resolution, bool saved)
    {
        var view = Render();
        Field(view, "Hub").Change("edited");
        view.FindAll("aside button").Single(b => b.TextContent.Contains("Other procedure")).Click();
        Button(view, resolution).Click();
        Assert.Equal("Other procedure", view.Find("main h2").TextContent);
        Assert.Equal(saved, service.SavedValues is not null);
    }

    [Fact]
    public void FailedSaveRetainsGuardAndDestinationUntilDiscard()
    {
        service.FailSave = true;
        var view = Render();
        Field(view, "Hub").Change("edited");
        Field(view, "Progetto corrente").Change("Second project");
        Button(view, "Salva e continua").Click();
        Assert.Equal("Test project", service.CurrentProject.Name);
        Assert.Contains("Save failed", view.Markup);
        Assert.Contains("Progetto: Second project", view.Markup);
        Button(view, "Scarta e continua").Click();
        Assert.Equal("Second project", service.CurrentProject.Name);
    }

    [Fact]
    public void ChangingTheStepSelectionDoesNotRaiseTheUnsavedChangesGuard()
    {
        // "Salva parametri" persists values, not the chosen steps/operation: asking to save a selection would offer something that cannot be saved.
        var view = Render();
        Field(view, "Create").Change(false);
        Field(view, "Progetto corrente").Change("Second project");
        Assert.Empty(view.FindAll("[role=dialog][aria-label=\"Modifiche non salvate\"]"));
        Assert.Equal("Second project", service.CurrentProject.Name);
    }

    [Fact]
    public void NewProjectWaitsForGuardAndUsesCapturedName()
    {
        var view = Render();
        Field(view, "Hub").Change("changed-hub");
        Button(view, "Nuovo progetto…").Click();
        Field(view, "Nome del nuovo progetto").Change("New destination");
        Button(view, "Crea progetto").Click();
        Assert.Null(service.CreatedName);
        Button(view, "Scarta e continua").Click();
        Assert.Equal("New destination", service.CreatedName);
        Assert.Equal("New destination", service.CurrentProject.Name);
    }

    [Fact]
    public void SaveDoesNotPersistSecretsAndLoadIgnoresStoredSecrets()
    {
        service.Initial["password"] = "must-not-load";
        var view = Render();
        Assert.Equal("", Value(view, "Password"));
        Field(view, "Password").Change("private-value");
        Button(view, "Salva parametri").Click();
        Assert.DoesNotContain("password", service.SavedValues!.Keys);
    }

    // Tenant and subscription are project context: they live in the context bar, not in the operation form.
    static string ContextLabel(string label) => label switch { "Tenant" => "Tenant del progetto", "Subscription" => "Subscription del progetto", _ => label };

    [Theory]
    [InlineData("Tenant", "tenant")]
    [InlineData("Subscription", "subscription")]
    [InlineData("Resource group", "group")]
    public void IdenticalContextDoesNotClearAnyResource(string label, string value)
    {
        var view = Render();
        if (label is "Tenant" or "Subscription") OpenContext(view);
        Field(view, ContextLabel(label)).Change(value);
        Assert.Equal("hub", Value(view, "Hub"));
        Assert.Equal("vnet-id", Value(view, "VNet"));
        Assert.Equal("cert.pem", Value(view, "Certificate"));
        Assert.Equal("westeurope", Value(view, "Region"));
    }

    [Theory]
    [InlineData("Tenant")]
    [InlineData("Subscription")]
    [InlineData("Resource group")]
    public void ChangedContextClearsKnownManualAndBrowsedResourcesNotLocalPathsOrRegion(string label)
    {
        var view = Render();
        if (label is "Tenant" or "Subscription") OpenContext(view);
        Field(view, ContextLabel(label)).Change("different-context");
        Assert.Equal("", Value(view, "Hub"));
        Assert.Equal("", Value(view, "VNet"));
        Assert.Equal("cert.pem", Value(view, "Certificate"));
        Assert.Equal("westeurope", Value(view, "Region"));
        Assert.Equal("unrelated", Value(view, "Unknown"));
    }

    [Fact]
    public void RequiredValidationBlocksRunBeforeConfirmation()
    {
        var view = Render();
        Field(view, "Resource group").Change("");
        Field(view, "Delete").Change(true);
        Button(view, "Esegui").Click();
        Assert.Contains("Campo obbligatorio: Resource group", view.Markup);
        Assert.Empty(view.FindAll("[aria-label='Conferma operazioni distruttive']"));
        Assert.Null(service.ExecutionValues);
        Button(view, "Dry run").Click();
        Assert.Null(service.ExecutionValues);
    }

    [Fact]
    public void DestructiveConfirmationLocksContextAndRunsClonedSnapshot()
    {
        var view = Render();
        Field(view, "Delete").Change(true);
        Button(view, "Esegui").Click();
        Assert.Null(service.ExecutionValues);
        Assert.Contains("Test project", view.Find("[aria-label='Conferma operazioni distruttive']").TextContent);
        Assert.True(Field(view, "Hub").HasAttribute("disabled"));
        Field(view, "Hub").Change("not-the-confirmed-hub");
        Field(view, "Progetto corrente").Change("Second project");
        Field(view, "Delete").Change(false);
        // A mutable catalog should not alter the already captured execution.
        service.Procedures[0].Steps.Single(s => s.Id == "delete").Parameters.Clear();
        Button(view, "Confermo l'esecuzione").Click();
        view.WaitForAssertion(() => Assert.NotNull(service.ExecutionValues));
        Assert.Equal("hub", service.ExecutionValues!["hubName"]);
        Assert.Equal("Test project", service.ExecutedProject!.Name);
        Assert.Contains(service.ExecutionSteps!, s => s.Id == "delete");
        Assert.Contains("hubName", service.ExecutionSteps!.Single(s => s.Id == "delete").Parameters);
    }

    [Fact]
    public void DestructiveBackDoesNotExecuteAndRestoresEditing()
    {
        var view = Render();
        Field(view, "Delete").Change(true);
        Button(view, "Esegui").Click();
        Button(view, "Indietro").Click();
        Assert.Null(service.ExecutionValues);
        Assert.False(Field(view, "Hub").HasAttribute("disabled"));
    }

    [Fact]
    public void DependenciesAreCheckedMarkedAndOwnSelectionCanBeRemoved()
    {
        var view = Render();
        Field(view, "Create").Change(false);
        Field(view, "Delete").Change(true);
        Assert.True(Field(view, "Create").HasAttribute("checked"));
        Assert.True(Field(view, "Create").HasAttribute("disabled"));
        Assert.Contains("Dipendenza automatica", view.Markup);
        Field(view, "Delete").Change(false);
        Assert.False(Field(view, "Create").HasAttribute("checked"));
        Assert.False(Field(view, "Create").HasAttribute("disabled"));
    }


    [Fact]
    public void AppOpensOnAzureOverviewGroupedByRoleAndLoadsOnDemand()
    {
        leaveStart = false;
        service.BrowseResult =
        [
            new("hub1", "/subscriptions/s/resourceGroups/rg-a/providers/Microsoft.Devices/IotHubs/hub1", "rg-a · Microsoft.Devices/IotHubs · uksouth"),
            new("vnet1", "/subscriptions/s/resourceGroups/rg-b/providers/Microsoft.Network/virtualNetworks/vnet1", "rg-b · Microsoft.Network/virtualNetworks · uksouth"),
            new("thing", "/subscriptions/s/resourceGroups/rg-b/providers/Microsoft.Foo/things/thing", "rg-b · Microsoft.Foo/things · uksouth")
        ];
        var view = Render();
        Assert.NotEmpty(view.FindAll("section[aria-label='Panoramica risorse Azure']"));
        Assert.Empty(view.FindAll("[aria-label=Hub]")); // procedure form and its toolbar are not shown
        Assert.Null(service.BrowseKind); // nothing is loaded until asked
        Button(view, "Carica risorse da Azure").Click();
        view.WaitForAssertion(() => Assert.Equal("azureResources", service.BrowseKind));
        Assert.Equal("subscription", service.BrowseValues!["subscriptionId"]);
        Assert.Equal("true", service.BrowseValues["__allResourceGroups"]);
        view.WaitForAssertion(() => Assert.Contains("hub1", view.Markup));
        Assert.Contains("hub1", view.Find("details[aria-label='Hub e provisioning']").TextContent);
        Assert.Contains("vnet1", view.Find("details[aria-label='Rete']").TextContent);
        Assert.Contains("thing", view.Find("details[aria-label='Altro']").TextContent);
        Field(view, "Filtra per resource group").Change("rg-a");
        Assert.DoesNotContain("vnet1", view.Markup);
        Button(view, "Vai alle procedure →").Click();
        Assert.NotEmpty(view.FindAll("[aria-label=Hub]"));
        view.Find("aside button[aria-label='Risorse Azure']").Click(); // back to the overview, loaded data kept
        Assert.Contains("hub1", view.Markup);
    }
    [Fact]
    public void PrerequisitesOpenInADialogAndCloseAgain()
    {
        Services.AddSingleton(new LocalPrerequisiteService((exe, args, ct) => Task.FromResult(new ProbeResult(0, "test-version"))));
        var view = Render();
        Assert.Empty(view.FindAll("[aria-label='Prerequisiti locali']"));
        Button(view, "Prerequisiti").Click();
        var dialog = view.Find("[role=dialog][aria-label='Prerequisiti locali']");
        view.WaitForAssertion(() => Assert.Contains("test-version", dialog.TextContent));
        Button(view, "Chiudi").Click();
        Assert.Empty(view.FindAll("[aria-label='Prerequisiti locali']"));
    }

    [Fact]
    public void ExplorerOnlyListsResourcesAndHasNoLocalResourceViews()
    {
        var view = Render();
        Assert.Empty(view.FindAll("button[role=tab]"));
        Assert.DoesNotContain("Risorse locali", view.Markup);
        Field(view, "Tipo risorse da esplorare").Change("azureIotHub");
        Button(view, "Esplora").Click();
        view.WaitForAssertion(() => Assert.Contains("nessun parametro selezionato", view.Markup));
        Assert.DoesNotContain("Aggiungi al progetto", view.Markup);
        Assert.Empty(inventory.Items);
    }

    [Fact]
    public void EmptyCatalogAndProcedureSearchAreSafe()
    {
        var view = Render();
        Field(view, "Cerca procedure").Input("other");
        Assert.Single(view.FindAll("aside button:not([aria-expanded]):not([aria-label=\"Risorse Azure\"])"));
        Field(view, "Cerca procedure").Input("no-match");
        Assert.Contains("Nessuna procedura corrisponde", view.Markup);
    }

    [Fact]
    public void EmptyCatalogAllowsProjectCreationButNotExecution()
    {
        service.Catalog.Clear();
        var view = Render();
        Assert.Contains("Nessuna procedura disponibile", view.Markup);
        Assert.True(Button(view, "Esegui").HasAttribute("disabled"));
        Button(view, "Nuovo progetto…").Click();
        Field(view, "Nome del nuovo progetto").Change("Empty project");
        Button(view, "Crea progetto").Click();
        Assert.Equal("Empty project", service.CurrentProject.Name);
        Button(view, "Salva parametri").Click();
        Assert.Null(service.SavedValues);
    }

    [Fact]
    public void SubnetExplorerUsesExplicitSavedVnetWithoutChangingProcedureValues()
    {
        var vnetId = "/subscriptions/subscription/resourceGroups/group/providers/Microsoft.Network/virtualNetworks/lan";
        inventory.Items.Add(new("vnet-key", "azurevirtualnetwork", "LAN", vnetId, "group", DateTimeOffset.UtcNow));
        var view = Render();
        Field(view, "Tipo risorse da esplorare").Change("azureSubnet");
        Field(view, "VNet salvata").Change(vnetId);
        Button(view, "Esplora").Click();
        view.WaitForAssertion(() => Assert.Equal("azureSubnet",service.BrowseKind));
        Assert.Equal(vnetId,service.BrowseValues!["vnetId"]);
        Assert.Equal("vnet-id",Value(view,"VNet"));
    }

    sealed class TestInventory : IResourceInventory
    {
        public List<SavedResource> Items = [];
        public ProjectInfo? LastLoadedProject, LastSavedProject;
        public string? RemovedKey;
        public IReadOnlyList<SavedResource> Load(ProjectInfo project) { LastLoadedProject = project; return Items.ToArray(); }
        public SavedResource Save(ProjectInfo project, string kind, ResourceChoice choice)
        {
            LastSavedProject = project;
            var saved = new SavedResource(Guid.NewGuid().ToString(), kind, choice.Label, choice.Value, choice.Details, DateTimeOffset.UtcNow);
            Items.Add(saved); return saved;
        }
        public void Remove(ProjectInfo project, string key) { RemovedKey = key; Items.RemoveAll(x => x.Key == key); }
    }
    sealed class TestService : IDesktopService
    {
        public string ConfigurationRoot => "test";
        public ProjectContext ProjectContext { get; private set; } = new("tenant", "subscription");
        public void SetProjectContext(ProjectContext context) => ProjectContext = context;
        public string ProjectRegion { get; private set; } = "";
        public void SetProjectRegion(string? region) => ProjectRegion = region ?? "";
        public ShellLayout Layout { get; private set; } = ShellLayout.Default;
        public int LayoutSaves;
        public TaskCompletionSource<int>? Gate;
        public void SaveLayout(ShellLayout layout) { Layout = layout; LayoutSaves++; }
        public ProjectInfo CurrentProject { get; private set; } = new("Test project", "test/project");
        public IReadOnlyList<ProjectInfo> Projects => [CurrentProject, new("Second project", "test/second")];
        public List<ProcedureManifest> Catalog { get; } = [Manifest("Test procedure"), Manifest("Other procedure")];
        public IReadOnlyList<ProcedureManifest> Procedures => Catalog;
        public Dictionary<string, string> Initial = new() { ["tenantId"] = "tenant", ["subscriptionId"] = "subscription", ["resourceGroup"] = "group", ["hubName"] = "hub", ["vnetId"] = "vnet-id", ["certificateFile"] = "cert.pem", ["region"] = "westeurope", ["unknown"] = "unrelated" };
        public Dictionary<string, string>? SavedValues, ExecutionValues;
        public IReadOnlyList<ProcedureStep>? ExecutionSteps;
        public ProjectInfo? ExecutedProject;
        public string? CreatedName;
        public bool FailSave;
        public IReadOnlyList<ResourceChoice>? BrowseResult;
        public Dictionary<string, IReadOnlyList<ResourceChoice>> BrowseByKind = new(StringComparer.OrdinalIgnoreCase);
        public string? BrowseKind;
        public Dictionary<string,string>? BrowseValues;
        static ProcedureManifest Manifest(string name) => new()
        {
            Id = name, Name = name, Description = "Description", Technology = "powershell", ManifestPath = "test/procedure.json",
            Parameters = [Parameter("tenantId", "Tenant", "azureTenant"), Parameter("subscriptionId", "Subscription", "azureSubscription"), Parameter("resourceGroup", "Resource group", "azureResourceGroup"), Parameter("hubName", "Hub"), Parameter("vnetId", "VNet", "azureVirtualNetwork"), Parameter("certificateFile", "Certificate", "configurationCertificate"), Parameter("region", "Region", "azureLocation"), Parameter("unknown", "Unknown"), new() { Id = "password", Label = "Password", EnvironmentVariable = "PASSWORD", Secret = true, Required = false }],
            Steps = [new() { Id = "create", Name = "Create", Description = "Create", Script = "test.ps1", Parameters = ["tenantId", "subscriptionId", "resourceGroup", "hubName", "vnetId", "certificateFile", "region", "unknown", "password"] }, new() { Id = "delete", Name = "Delete", Description = "Delete", Script = "delete.ps1", Destructive = true, DependsOn = ["create"], Parameters = ["hubName"] }]
        };
        static ProcedureParameter Parameter(string id, string label, string? browse = null) => new() { Id = id, Label = label, EnvironmentVariable = id.ToUpperInvariant(), Browse = browse };
        public ProjectInfo CreateProject(string name) { CreatedName = name; return new(name, "test/" + name); }
        public void SelectProject(string name) => CurrentProject = new(name, "test/" + name);
        public Dictionary<string, string> LoadValues(ProcedureManifest p) => new(Initial);
        public void SaveValues(ProcedureManifest p, IReadOnlyDictionary<string, string> values) { if (FailSave) throw new IOException("Save failed"); SavedValues = new(values); }
        public IReadOnlyList<ProcedureStep> ExpandSteps(ProcedureManifest p, IEnumerable<string> ids)
        {
            HashSet<string> included = new(ids);
            void Include(string id) { foreach (var dependency in p.Steps.Single(s => s.Id == id).DependsOn) if (included.Add(dependency)) Include(dependency); }
            foreach (var id in included.ToArray()) Include(id);
            return p.Steps.Where(s => included.Contains(s.Id)).ToArray();
        }
        public Task<IReadOnlyList<ResourceChoice>> BrowseAsync(string kind, IReadOnlyDictionary<string, string> values, Action<string> log, CancellationToken token) { BrowseKind = kind; BrowseValues = new(values); return Task.FromResult<IReadOnlyList<ResourceChoice>>(BrowseByKind.TryGetValue(kind, out var byKind) ? byKind : BrowseResult ?? [new("found-resource", "found-value", "details")]); }
        public Task<int> ExecuteAsync(ProcedureManifest p, IReadOnlyList<ProcedureStep> steps, IReadOnlyDictionary<string, string> values, bool dryRun, Action<string> log, CancellationToken token)
        { ExecutionValues = new(values); ExecutionSteps = steps; ExecutedProject = CurrentProject; if (Gate is null) return Task.FromResult(0); log("running-line"); return Gate.Task; }
        public string ExportManualScript(ProcedureManifest p, IReadOnlyList<ProcedureStep> steps, IReadOnlyDictionary<string, string> values) => "manual.ps1";
    }
}
