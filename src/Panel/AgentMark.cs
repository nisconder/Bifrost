using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace HarnessBridge.Panel;

// Only the four bundled product assets are loaded. Every mark has an adjacent text label.
public sealed class AgentMark : FrameworkElement
{
    public static readonly DependencyProperty HostProperty = DependencyProperty.Register(
        nameof(Host), typeof(string), typeof(AgentMark),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public string Host { get => (string)GetValue(HostProperty); set => SetValue(HostProperty, value); }

    private static readonly ImageSource Codex = Png("codex.png");
    private static readonly ImageSource Antigravity = Png("antigravity.png");
    private static readonly ImageSource Pi = Vector("pi.svg");
    private static readonly ImageSource Grok = Vector("grok.svg");
    private static readonly Pen Rim = new(Ink.Brush("#DFE4ED"), 1);

    static AgentMark() => Rim.Freeze();

    public AgentMark()
    {
        SnapsToDevicePixels = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    private static Stream Resource(string name) =>
        typeof(AgentMark).Assembly.GetManifestResourceStream("Hosts." + name)
        ?? throw new InvalidOperationException($"Missing panel asset {name}");

    private static ImageSource Png(string name)
    {
        using var stream = Resource(name);
        var image = new PngBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        image.Freeze();
        return image;
    }

    // Pi and Grok contain only filled paths. Keep their original geometry and colors.
    private static ImageSource Vector(string name)
    {
        using var stream = Resource(name);
        var svg = XElement.Load(stream);
        var group = new DrawingGroup();
        foreach (var element in svg.Elements(svg.Name.Namespace + "path"))
        {
            var fill = element.Attribute("fill")!.Value;
            var brush = fill == "currentColor" ? Brushes.Black : Ink.Brush(fill);
            var shape = Geometry.Parse("F1 " + element.Attribute("d")!.Value);
            group.Children.Add(new GeometryDrawing(brush, null, shape));
        }
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 1) return;
        double cx = ActualWidth / 2, cy = ActualHeight / 2;
        var plate = new Rect(cx - size / 2 + .5, cy - size / 2 + .5, size - 1, size - 1);
        dc.DrawRoundedRectangle(Brushes.White, null, plate, size * .24, size * .24);

        // The two PNGs include their own margins. DrawingImage uses the ink bounds.
        var (logo, scale) = Host switch
        {
            "codex" => (Codex, 1d),
            "antigravity" => (Antigravity, 1d),
            "pi" => (Pi, .67),
            "grok-build" => (Grok, .72),
            _ => (null, 0d)
        };
        if (logo is null)
        {
            // Unassigned or unrecognized host.
            var pen = Ink.Stroke(Ink.Brush("#61708A"), size * .065);
            for (int i = -1; i <= 1; i++)
            {
                double y = cy + i * size * .16;
                dc.DrawLine(pen, new(cx - size * .22, y), new(cx + (i == 0 ? .04 : .22) * size, y));
            }
        }
        else
        {
            double factor = size * scale / Math.Max(logo.Width, logo.Height);
            double w = logo.Width * factor, h = logo.Height * factor;
            dc.DrawImage(logo, new Rect(cx - w / 2, cy - h / 2, w, h));
        }
        dc.DrawRoundedRectangle(null, Rim, plate, size * .24, size * .24);
    }
}
