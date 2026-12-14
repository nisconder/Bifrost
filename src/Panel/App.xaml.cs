using System.IO;
using System.Windows;

namespace HarnessBridge.Panel;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            string root=ProjectPanel.DefaultRoot;
            string? workspace=null,settingsHost=null;
            for (int i=0;i<e.Args.Length;i+=2)
            {
                if (i+1==e.Args.Length) throw new ArgumentException("缺少参数值。");
                string value=e.Args[i+1];
                switch (e.Args[i])
                {
                    case "--data": root=Path.GetFullPath(value); break;
                    case "--workspace": workspace=Path.GetFullPath(value); break;
                    case "--settings" when value is "pi" or "codex": settingsHost=value; break;
                    default: throw new ArgumentException("支持 --data <目录>、--workspace <目录> 和 --settings pi|codex。");
                }
            }
            if (settingsHost is not null && !Directory.Exists(workspace))
                throw new ArgumentException("打开模型设置时请用 --workspace 指定当前工程目录。");
            new PanelWindow(root,workspace){InitialSettingsHost=settingsHost}.Show();
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message,"Bifrost",MessageBoxButton.OK,MessageBoxImage.Error);
            Shutdown(1);
        }
    }
}
