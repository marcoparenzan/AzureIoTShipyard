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
            // Same precedence as the console: env var, then S:\, then the per-user profile if S: is missing.
            var configRoot = Environment.GetEnvironmentVariable("AZURE_IOT_SHIPYARD_CONFIG_PATH");
            if (string.IsNullOrWhiteSpace(configRoot))
                configRoot = Directory.Exists(@"S:\") ? @"S:\"
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AzureIoTShipyard");
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddWindowsFormsBlazorWebView();
            services.AddSingleton<IResourceInventory>(new ResourceInventoryStore(configRoot));
            services.AddSingleton<LocalPrerequisiteService>();
            services.AddSingleton<IScenarioService>(new ScenarioService(configRoot));
            services.AddSingleton<IDesktopService>(new DesktopService(configRoot, Path.Combine(AppContext.BaseDirectory, "procedures")));
            using var provider = services.BuildServiceProvider();
            using var form = new Form { Text = "Azure IoT Shipyard", WindowState = FormWindowState.Maximized, MinimumSize = new System.Drawing.Size(1100, 700) };
            var view = new BlazorWebView { Dock = DockStyle.Fill, HostPage = "wwwroot/index.html", Services = provider };
            Func<Task<bool>>? closeGuard = null;
            bool closeApproved = false, closePending = false;
            int ConfirmClose(bool busy)
            {
                if (busy)
                {
                    MessageBox.Show(form, "Operazione in corso. Annullala e attendi il completamento prima di chiudere.", "Shipyard", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }
                return MessageBox.Show(form, "Salvare i parametri modificati prima di chiudere?\nSì: salva. No: scarta. Annulla: resta nell'app.", "Modifiche non salvate", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning) switch
                {
                    DialogResult.Yes => 1,
                    DialogResult.No => 2,
                    _ => 0
                };
            }
            view.RootComponents.Add<Components.Workspace>("#app", new Dictionary<string, object?>
            {
                [nameof(Components.Workspace.RegisterCloseGuard)] = (Action<Func<Task<bool>>>)(guard => closeGuard = guard),
                [nameof(Components.Workspace.ConfirmClose)] = (Func<bool, int>)ConfirmClose
            });
            form.FormClosing += async (_, e) =>
            {
                if (closeApproved || closeGuard is null || e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing or CloseReason.ApplicationExitCall) return;
                e.Cancel = true;
                if (closePending) return;
                closePending = true;
                try
                {
                    if (await closeGuard()) { closeApproved = true; form.Close(); }
                }
                catch (Exception ex) { MessageBox.Show(form, ex.Message, "Chiusura non riuscita", MessageBoxButtons.OK, MessageBoxIcon.Error); }
                finally { closePending = false; }
            };
            form.Controls.Add(view);
            Application.Run(form);
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Avvio Shipyard non riuscito", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
}
