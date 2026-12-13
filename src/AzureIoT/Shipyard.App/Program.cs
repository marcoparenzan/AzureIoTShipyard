using DotNetAzureHarness.Modules.Network;
using DotNetAzureHarness.Operations;
using DotNetAzureHarness.UI;
using Shipyard.Edge;
using Shipyard.Module;
using Microsoft.AspNetCore.Components.WebView.WindowsForms;
using Microsoft.Extensions.DependencyInjection;

namespace Shipyard.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        try
        {
            var state = new HarnessState();
            var services = new ServiceCollection();
            services.AddWindowsFormsBlazorWebView();
            services.AddSingleton(state);
            services.AddSingleton(new ParameterStore(Environment.GetEnvironmentVariable("AZURE_HARNESS_CONFIG_PATH") is { Length: > 0 } custom ? custom : Path.Combine(IotModule.DefaultConfigRoot, "app-settings.json")));
            services.AddSingleton(new AzureConnector());
            services.AddSingleton<IOperationGuides>(ShipyardGuides.Load());
            // Modules are compiled in: add one line per module.
            // One naming convention for every module; its templates are changed by naming.json.
            var naming = new TemplateNaming(Path.Combine(IotModule.DefaultConfigRoot, "naming.json"));
            services.AddSingleton<INamingConvention>(naming);
            services.AddSingleton<IHarnessModule>(new IotModule(IotModule.DefaultConfigRoot, naming));
            services.AddSingleton<IHarnessModule>(new HubDeviceModule());
            services.AddSingleton<IHarnessModule>(new ClassicDpsModule());
            services.AddSingleton<IHarnessModule>(new EdgeModule());
            services.AddSingleton<IHarnessModule, NetworkModule>();
            using var provider = services.BuildServiceProvider();

            using var form = new Form { Text = "Azure IoT Shipyard", WindowState = FormWindowState.Maximized, MinimumSize = new Size(1000, 650) };
            var view = new BlazorWebView { Dock = DockStyle.Fill, HostPage = "wwwroot/index.html", Services = provider };
            view.RootComponents.Add<HarnessShell>("#app", new Dictionary<string, object?> { [nameof(HarnessShell.Title)] = "Azure IoT Shipyard" });
            form.FormClosing += (_, e) =>
            {
                if (state.Busy && e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = MessageBox.Show(form, "An operation is running. Azure may complete it even if you close. Close anyway?",
                        "Azure IoT Shipyard", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes;
                }
            };
            form.Controls.Add(view);
            Application.Run(form);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Azure IoT Shipyard could not start", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
