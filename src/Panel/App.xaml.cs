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
            for (var args=e.Args.AsSpan(); !args.IsEmpty; args=args[2..])
                switch (args)
                {
                    case [_]: throw new ArgumentException("缺少参数值。");
                    case ["--data",var data,..]: root=Path.GetFullPath(data); break;
                    case ["--workspace",var path,..]: workspace=Path.GetFullPath(path); break;
                    case ["--settings","pi" or "codex",..]: settingsHost=args[1]; break;
                    default: throw new ArgumentException("支持 --data <目录>、--workspace <目录> 和 --settings pi|codex。");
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
