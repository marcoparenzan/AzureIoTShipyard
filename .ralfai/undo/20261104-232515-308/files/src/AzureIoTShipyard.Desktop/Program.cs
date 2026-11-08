using AzureIoTShipyard.Desktop.Core;
using Microsoft.AspNetCore.Components.WebView.WindowsForms;
using Microsoft.Extensions.DependencyInjection;

namespace AzureIoTShipyard.Desktop;
internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddWindowsFormsBlazorWebView();
            services.AddSingleton<IResourceInventory>(new ResourceInventoryStore(@"D:\Configurations\AzureIoTShipyard"));
            services.AddSingleton<LocalPrerequisiteService>();
            services.AddSingleton<IDesktopService>(new DesktopService(@"D:\Configurations\AzureIoTShipyard", Path.Combine(AppContext.BaseDirectory, "procedures")));
            using var provider = services.BuildServiceProvider();
            using var form = new Form { Text = "Azure IoT Shipyard", WindowState = FormWindowState.Maximized, MinimumSize = new System.Drawing.Size(1100, 700) };
            var view = new BlazorWebView { Dock = DockStyle.Fill, HostPage = "wwwroot/index.html", Services = provider };
            view.RootComponents.Add<Components.Workspace>("#app");
            form.Controls.Add(view);
            Application.Run(form);
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Avvio Shipyard non riuscito", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
}
