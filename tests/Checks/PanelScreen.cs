using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HarnessBridge.Panel;

namespace HarnessBridge.Checks;

internal sealed class PanelScreen
{
    internal readonly PanelWindow Window;
    private readonly string output;
    internal PanelScreen(string output,string root,string? workspace=null)
    {
        this.output=output;
        var app=Application.Current??new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        Window=new PanelWindow(root,workspace){ShowInTaskbar=false,ShowActivated=false,
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-20000,Top=0,Width=1312,Height=862};
    }

    internal T Control<T>(string name) where T:class=>Window.FindName(name) as T ??
        throw new InvalidOperationException($"Missing {name} ({typeof(T).Name})");

    internal void Click(string name)=>Control<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    internal string Text(string name)=>Control<TextBlock>(name).Text;
    internal void Wait(Func<bool> condition,[System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? check=null)
    {
        var elapsed=Stopwatch.StartNew();
        while (!condition())
        {
            if (elapsed.Elapsed.TotalSeconds>20)
                throw new TimeoutException($"Panel timed out: {check}  {Text("TitleText")}  {Text("Headline")}  {Text("SettingsMessage")}  {Text("Notice")}");
            var frame=new DispatcherFrame();
            var timer=new DispatcherTimer(TimeSpan.FromMilliseconds(60),DispatcherPriority.Background,(_,_)=>frame.Continue=false,Window.Dispatcher);
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }
    }

    internal void Capture(string name)
    {
        Window.UpdateLayout();
        var content=(FrameworkElement)Window.Content;
        var bitmap=new RenderTargetBitmap((int)content.ActualWidth,(int)content.ActualHeight,96,96,PixelFormats.Pbgra32);
        bitmap.Render(content);
        Save(name,bitmap);
    }

    private void Save(string name,BitmapSource bitmap)
    {
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file=File.Create(Path.Combine(output,name));encoder.Save(file);
    }

    internal void CheckHostMarks()
    {
        // Reuse one control as the lists do. Check ink inside the white plate so a
        // missing asset, a stale image, or a generic fallback cannot pass as a logo.
        var mark=new AgentMark();
        foreach(int size in new[]{20,21,24,27,31,38})
        foreach(int dpi in new[]{96,120,144,192})
        foreach(string host in new[]{"codex","antigravity","pi","grok-build","unknown"})
        {
            mark.Host=host;
            mark.Measure(new Size(size,size));
            mark.Arrange(new Rect(0,0,size,size));
            mark.UpdateLayout();
            int side=(int)Math.Ceiling(size*dpi/96d);
            var bitmap=new RenderTargetBitmap(side,side,dpi,dpi,PixelFormats.Pbgra32);
            bitmap.Render(mark);
            var pixels=new int[side*side];
            bitmap.CopyPixels(pixels,side*4,0);
            bool ink=pixels.Any(pixel=>{
                int r=(pixel>>16)&255,g=(pixel>>8)&255,b=pixel&255;
                return (pixel>>>24)>220 && (host switch
                {
                    "codex"=>b>220 && b-r>85 && b-g>90,
                    "antigravity"=>r>190 && g<135 && b<100,
                    "pi"=>r>220 && g>165 && g<210 && b<125,
                    "grok-build"=>r<55 && g<55 && b<55,
                    _=>r<140 && g>100 && g<150 && b>130 && b<185
                });
            });
            if(!ink)throw new InvalidOperationException($"Invalid {host} mark at {size} DIP, {dpi} DPI");
        }

        Window.UpdateLayout();
        var picker=Control<ListBox>("HostPicker");
        var last=(ListBoxItem)picker.ItemContainerGenerator.ContainerFromIndex(picker.Items.Count-1);
        double width=Math.Ceiling(last.TranslatePoint(new Point(last.ActualWidth,0),picker).X);
        var area=new Rect(0,0,width,picker.ActualHeight);
        var strip=new DrawingVisual();
        using(var dc=strip.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White,null,new Rect(0,0,width+24,area.Height+24));
            dc.DrawRectangle(new VisualBrush(picker){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=area},
                null,new Rect(12,12,width,area.Height));
        }
        var preview=new RenderTargetBitmap((int)(width+24)*2,(int)(area.Height+24)*2,192,192,PixelFormats.Pbgra32);
        preview.Render(strip);
        Save("host-picker.png",preview);
        Console.WriteLine("PASS four host logos and fallback at six panel sizes and four display scales");
    }
}
