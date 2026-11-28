using System.Diagnostics;
using System.Windows;

namespace HarnessBridge.Desktop;

public partial class App : Application
{
    private Mutex? instance;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            var options = LaunchOptions.Parse(e.Args);
            if (options.Side is null)
            {
                foreach (string side in new[] { "codex", "antigravity" })
                {
                    var child = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
                    foreach (var arg in e.Args) child.ArgumentList.Add(arg);
                    child.ArgumentList.Add("--side"); child.ArgumentList.Add(side);
                    Process.Start(child)?.Dispose();
                }
                Shutdown();
                return;
            }
            var pair = Pair.Create(options.Side, options.Session, true, options.Data, options.Port);
            string instanceKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(pair.DatabasePath)));
            instance = new Mutex(true, @"Local\HarnessBridge.UI." + instanceKey, out bool first);
            if (!first) { instance.Dispose(); instance = null; Shutdown(); return; }
            new MainWindow(pair).Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Harness Bridge", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instance?.ReleaseMutex(); instance?.Dispose();
        base.OnExit(e);
    }
}
