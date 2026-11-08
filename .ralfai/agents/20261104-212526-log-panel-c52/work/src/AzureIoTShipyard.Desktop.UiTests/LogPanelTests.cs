using AzureIoTShipyard.Desktop.Components;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AzureIoTShipyard.Desktop.UiTests;

public sealed class LogPanelTests : TestContext
{
    private readonly BrowserInstance browser = new();
    private readonly BrowserModule module;

    public LogPanelTests()
    {
        module = new BrowserModule(browser);
        Services.AddSingleton<IJSRuntime>(new BrowserRuntime(module));
    }

    [Fact]
    public void FiltersCaseInsensitivelyAndPreservesOriginalLineNumbers()
    {
        var cut = RenderPanel("Ready", "ERROR: device", "Done", "error: network");
        cut.Find("button[aria-label='Mostra ricerca log']").Click();
        cut.Find("input[type=search]").Input("ErRoR");

        Assert.Equal(new[] { "ERROR: device", "error: network" }, TextLines(cut));
        Assert.Equal(new[] { "2", "4" }, cut.FindAll("[data-log-line]").Select(e => e.GetAttribute("data-log-line")));
        Assert.Contains("2 di 4 righe", cut.Find("[role=status]").TextContent);
        cut.Find("button[aria-label='Mostra ricerca log']").Click();
        Assert.Equal(4, TextLines(cut).Length);
        Assert.Empty(cut.FindAll("input[type=search]"));
    }

    [Fact]
    public void FilteringRefreshesWhenParentUpdatesEvenForSameMutableList()
    {
        var lines = new List<string> { "ready" };
        var cut = RenderComponent<LogPanel>(p => p.Add(c => c.Lines, lines));
        cut.Find("button[aria-label='Mostra ricerca log']").Click();
        cut.Find("input[type=search]").Input("error");
        Assert.Contains("Nessuna riga corrisponde", cut.Markup);
        lines.Add("ERROR new");
        cut.SetParametersAndRender(p => p.Add(c => c.Lines, lines));
        Assert.Equal(new[] { "ERROR new" }, TextLines(cut));
    }

    [Fact]
    public void ClearInvokesParentCallback()
    {
        var calls = 0;
        var cut = RenderComponent<LogPanel>(p => p
            .Add(c => c.Lines, new[] { "a" })
            .Add(c => c.Clear, () => calls++));
        cut.Find("button[aria-label='Pulisci log']").Click();
        Assert.Equal(1, calls);
        // The parent owns the list; the panel must not mutate it itself.
        Assert.Equal(new[] { "a" }, TextLines(cut));
    }

    [Fact]
    public void ClearCallbackFailureShowsError()
    {
        var cut = RenderComponent<LogPanel>(p => p.Add(c => c.Clear,
            EventCallback.Factory.Create(this, () => Task.FromException(new InvalidOperationException("private detail")))));
        cut.Find("button[aria-label='Pulisci log']").Click();
        Assert.Contains("Impossibile pulire", cut.Find("[role=alert]").TextContent);
        Assert.DoesNotContain("private detail", cut.Markup);
    }

    [Fact]
    public void FollowTailOnlyScrollsWhenEnabledAndResumesOnToggle()
    {
        var cut = RenderPanel("one");
        cut.WaitForAssertion(() => Assert.True(browser.ScrollCalls > 0));
        cut.Find("input[type=checkbox]").Change(false);
        var before = browser.ScrollCalls;
        cut.SetParametersAndRender(p => p.Add(c => c.Lines, new[] { "one", "two" }));
        Assert.Equal(before, browser.ScrollCalls);
        Assert.Contains("Scorrimento manuale", cut.Find("[role=status]").TextContent);
        cut.Find("input[type=checkbox]").Change(true);
        cut.WaitForAssertion(() => Assert.True(browser.ScrollCalls > before));
    }

    [Fact]
    public void CopyUsesOnlyVisibleTextNotLineNumbersOrMarkup()
    {
        var cut = RenderPanel("hidden", "ERROR <b>first</b>", "error second");
        cut.Find("button[aria-label='Mostra ricerca log']").Click();
        cut.Find("input[type=search]").Input("error");
        cut.Find("button[aria-label='Copia log visibile']").Click();
        Assert.Equal("ERROR <b>first</b>\nerror second", browser.CopiedText);
        Assert.Contains("Log visibile copiato", cut.Find("[role=status]").TextContent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClipboardFailureShowsErrorAndCanBeRetried(bool throws)
    {
        browser.CopySucceeded = false;
        browser.CopyThrows = throws;
        var cut = RenderPanel("one");
        cut.Find("button[aria-label='Copia log visibile']").Click();
        Assert.Contains("Impossibile copiare", cut.Find("[role=alert]").TextContent);
        browser.CopySucceeded = true;
        browser.CopyThrows = false;
        cut.Find("button[aria-label='Copia log visibile']").Click();
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Contains("Log visibile copiato", cut.Find("[role=status]").TextContent);
    }

    [Fact]
    public void OutputIsEncodedAndEmptyOutputCannotBeCopied()
    {
        var cut = RenderPanel("<script>alert('x')</script><img src=x onerror=alert(1)>");
        Assert.Empty(cut.FindAll("script, img"));
        Assert.Equal("<script>alert('x')</script><img src=x onerror=alert(1)>", TextLines(cut).Single());
        cut.SetParametersAndRender(p => p.Add(c => c.Lines, Array.Empty<string>()));
        Assert.True(cut.Find("button[aria-label='Copia log visibile']").HasAttribute("disabled"));
        Assert.Contains("Nessun output disponibile", cut.Markup);
    }

    [Fact]
    public void HeightCanExpandAndCollapse()
    {
        var cut = RenderPanel("one");
        var button = cut.Find("button[aria-label='Cambia altezza log']");
        Assert.Equal("false", button.GetAttribute("aria-expanded"));
        button.Click();
        Assert.Contains("h-96", cut.Find("section").ClassName);
        Assert.Equal("true", button.GetAttribute("aria-expanded"));
        button.Click();
        Assert.Contains("h-56", cut.Find("section").ClassName);
    }

    [Fact]
    public void ScrollFailureShowsErrorWithoutAnInfiniteRenderLoop()
    {
        browser.ScrollThrows = true;
        var cut = RenderPanel("one");
        cut.WaitForAssertion(() => Assert.Contains("Scorrimento automatico non disponibile", cut.Find("[role=alert]").TextContent));
        var before = browser.ScrollCalls;
        cut.SetParametersAndRender(p => p.Add(c => c.Lines, new[] { "two" }));
        Assert.Equal(before, browser.ScrollCalls);
    }

    [Fact]
    public async Task DisposalReleasesBrowserInstanceAndModuleEvenWhenDisconnected()
    {
        browser.DisposeThrows = true;
        var cut = RenderPanel("one");
        await cut.InvokeAsync(() => cut.Instance.DisposeAsync().AsTask());
        Assert.True(browser.ElementReleased);
        Assert.True(browser.ReferenceReleased);
        Assert.True(module.ReferenceReleased);
        await cut.InvokeAsync(() => cut.Instance.DisposeAsync().AsTask());
        Assert.Equal(1, browser.DisposeCalls);
    }

    private IRenderedComponent<LogPanel> RenderPanel(params string[] lines) =>
        RenderComponent<LogPanel>(p => p.Add(c => c.Lines, lines));

    private static string[] TextLines(IRenderedComponent<LogPanel> cut) =>
        cut.FindAll("[data-log-text]").Select(e => e.TextContent).ToArray();

    // Strict browser mocks exercise the real component lifecycle without browser APIs.
    private sealed class BrowserRuntime(BrowserModule module) : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            Assert.Equal("import", identifier);
            Assert.Equal("./js/log-panel.js", args![0]);
            return ValueTask.FromResult((TValue)(object)module);
        }
    }

    private sealed class BrowserModule(BrowserInstance browser) : IJSObjectReference
    {
        public bool ReferenceReleased { get; private set; }
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            Assert.Equal("create", identifier);
            Assert.IsType<ElementReference>(args![0]);
            return ValueTask.FromResult((TValue)(object)browser);
        }

        public ValueTask DisposeAsync()
        {
            ReferenceReleased = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class BrowserInstance : IJSObjectReference
    {
        public int ScrollCalls { get; private set; }
        public int DisposeCalls { get; private set; }
        public string? CopiedText { get; private set; }
        public bool CopySucceeded { get; set; } = true;
        public bool CopyThrows { get; set; }
        public bool ScrollThrows { get; set; }
        public bool DisposeThrows { get; set; }
        public bool ElementReleased { get; private set; }
        public bool ReferenceReleased { get; private set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            switch (identifier)
            {
                case "scrollToTail":
                    ScrollCalls++;
                    if (ScrollThrows) throw new JSException("scroll failed");
                    break;
                case "copy":
                    CopiedText = (string)args![0]!;
                    if (CopyThrows) throw new JSException("clipboard denied");
                    return ValueTask.FromResult((TValue)(object)CopySucceeded);
                case "dispose":
                    ElementReleased = true;
                    DisposeCalls++;
                    if (DisposeThrows) throw new JSDisconnectedException("disconnected");
                    break;
                default: throw new InvalidOperationException($"Unexpected JS call: {identifier}");
            }
            return ValueTask.FromResult(default(TValue)!);
        }

        public ValueTask DisposeAsync()
        {
            ReferenceReleased = true;
            if (DisposeThrows) throw new JSDisconnectedException("disconnected");
            return ValueTask.CompletedTask;
        }
    }
}
