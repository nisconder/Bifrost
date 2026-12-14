using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace HarnessBridge.Panel;

internal static class Ink
{
    private static readonly Dictionary<string,SolidColorBrush> BrushesByColor=new();
    public static SolidColorBrush Brush(string hex)
    {
        if(BrushesByColor.TryGetValue(hex,out var value))return value;
        var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        BrushesByColor.Add(hex,brush);
        return brush;
    }
    public static Brush Tone(string? tone,string? variant=null) => Brush((tone,variant) switch
    {
        ("green","soft")=>"#E1F6EC",("green","nav")=>"#61DBB9",("green",_)=>"#08795E",
        ("red","soft")=>"#FFEDEA",("red","nav")=>"#FF9E98",("red",_)=>"#BC4045",
        ("amber","soft")=>"#FFF2D9",("amber","nav")=>"#FFCF82",("amber",_)=>"#965507",
        ("blue","soft")=>"#E8ECFF",("blue","nav")=>"#A6B5FF",("blue",_)=>"#4855C7",
        (_,"soft")=>"#EFF2F7",(_,"nav")=>"#A8B5D2",_=>"#59677F"
    });
    public static Pen Stroke(Brush color,double width)=>new(color,width)
        {StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round};
}

public sealed class StatusBrush : IValueConverter
{
    public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>Ink.Tone(value as string,parameter as string);
    public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing;
}

// Scalable, theme-aware strokes on a 24-unit grid. No dependency on an icon font.
public sealed class Symbol : Control
{
    public static readonly DependencyProperty KindProperty=DependencyProperty.Register(nameof(Kind),typeof(string),typeof(Symbol),new FrameworkPropertyMetadata("",FrameworkPropertyMetadataOptions.AffectsRender));
    public string Kind {get=>(string)GetValue(KindProperty);set=>SetValue(KindProperty,value);}
    public Symbol(){Focusable=false;IsHitTestVisible=false;}
    private static readonly Dictionary<string,Geometry> Shapes=new()
    {
        ["folder"]=Geometry.Parse("M3,19 L3,5 Q3,4 4,4 L9,4 11,7 H20 Q21,7 21,8 V18 Q21,20 19,20 H5 Q3,20 3,19 M3,10 H21"),
        ["search"]=Geometry.Parse("M17,10.5 A6.8,6.8 0 1 1 3.4,10.5 A6.8,6.8 0 1 1 17,10.5 M15.3,15.3 L21,21"),
        ["down"]=Geometry.Parse("M6,9 L12,15 18,9"),
        ["right"]=Geometry.Parse("M9,6 L15,12 9,18"),
        ["back"]=Geometry.Parse("M10,5 L3,12 10,19 M3,12 H21"),
        ["close"]=Geometry.Parse("M6,6 L18,18 M18,6 L6,18"),
        ["plus"]=Geometry.Parse("M5,12 H19 M12,5 V19"),
        ["external"]=Geometry.Parse("M13,4 H20 V11 M20,4 L10,14 M9,5 H5 Q3,5 3,7 V18 Q3,20 5,20 H17 Q19,20 19,18 V15"),
        ["refresh"]=Geometry.Parse("M20,9 A8.2,8.2 0 1 0 20,15 M20,3 L20,9 14,9"),
        ["tasks"]=Geometry.Parse("M3,6 L5,8 8,4 M12,6 H21 M3,13 L5,15 8,11 M12,13 H21 M4,20 H7 M12,20 H21"),
        ["box"]=Geometry.Parse("M3,7 L12,2 21,7 V17 L12,22 3,17 Z M3,7 L12,12 21,7 M12,12 V22 M7.5,4.5 L16.5,9.5"),
        ["settings"]=Geometry.Parse("M3,7 H7 M13,7 H21 M3,17 H12 M18,17 H21 M13,7 A3,3 0 1 1 7,7 A3,3 0 1 1 13,7 M18,17 A3,3 0 1 1 12,17 A3,3 0 1 1 18,17"),
        ["clock"]=Geometry.Parse("M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 M12,7 V12 L15,14"),
        ["check"]=Geometry.Parse("M4,12 L9,17 20,6"),
        ["alert"]=Geometry.Parse("M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 M12,7 V13 M12,16 V16.3"),
        ["link"]=Geometry.Parse("M10,14 A4,4 0 0 1 10,8 L14,4 A4,4 0 0 1 20,10 L17,13 M14,10 A4,4 0 0 1 14,16 L10,20 A4,4 0 0 1 4,14 L7,11"),
        ["pulse"]=Geometry.Parse("M2,12 H7 L10,4 14,20 17,12 H22"),
        ["copy"]=Geometry.Parse("M10,9 H19 Q21,9 21,11 V19 Q21,21 19,21 H10 Q8,21 8,19 V11 Q8,9 10,9 M15,5 Q15,3 13,3 H5 Q3,3 3,5 V13 Q3,15 5,15"),
        ["file"]=Geometry.Parse("M5,3 H14 L20,9 V20 Q20,21 19,21 H5 Q4,21 4,20 V4 Q4,3 5,3 M14,3 V9 H20 M8,13 H16 M8,17 H14"),
        ["chat"]=Geometry.Parse("M7,18 L3,21 V6 Q3,3 6,3 H18 Q21,3 21,6 V15 Q21,18 18,18 Z M8,8 H16 M8,13 H13"),
        ["database"]=Geometry.Parse("M20,6 A8,3 0 1 1 4,6 A8,3 0 1 1 20,6 M4,6 V18 A8,3 0 0 0 20,18 V6 M4,12 A8,3 0 0 0 20,12"),
        ["panel"]=Geometry.Parse("M4,4 H20 Q21,4 21,5 V19 Q21,20 20,20 H4 Q3,20 3,19 V5 Q3,4 4,4 M9,4 V20"),
        ["layers"]=Geometry.Parse("M3,7 L12,2 21,7 12,12 Z M3,12 L12,17 21,12 M3,17 L12,22 21,17"),
        ["code"]=Geometry.Parse("M8,7 L3,12 8,17 M16,7 L21,12 16,17 M14,4 L10,20"),
        ["activity"]=Geometry.Parse("M3,4 V19 Q3,21 5,21 H21 M7,15 L11,10 15,13 21,5"),
        ["question"]=Geometry.Parse("M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 M9.5,9 A2.5,2.5 0 1 1 13,11.3 Q12,12 12,13.5 M12,16.5 V16.7"),
        ["play"]=Geometry.Parse("M7,4 L20,12 7,20 Z")
    };
    protected override void OnRender(DrawingContext dc)
    {
        if(!Shapes.TryGetValue(Kind,out var geometry))return;
        double unit=Math.Min(ActualWidth,ActualHeight)/24;
        dc.PushTransform(new ScaleTransform(unit,unit));
        dc.DrawGeometry(null,Ink.Stroke(Foreground,Kind=="check"?2.8:1.8),geometry);
        dc.Pop();
    }
}

public sealed class BridgeMark : FrameworkElement
{
    public static DrawingImage WindowIcon()
    {
        var group=new DrawingGroup();
        using(var dc=group.Open())
        {
            dc.DrawRoundedRectangle(Ink.Brush("#19243F"),null,new Rect(0,0,46,46),11,11);
            dc.PushTransform(new TranslateTransform(3,3));
            DrawArches(dc);
            dc.Pop();
        }
        var result=new DrawingImage(group);
        result.Freeze();
        return result;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.PushTransform(new ScaleTransform(ActualWidth/40,ActualHeight/40));
        DrawArches(dc);
        dc.Pop();
    }

    private static void DrawArches(DrawingContext dc)
    {
        dc.DrawGeometry(null,Ink.Stroke(Ink.Brush("#73E3ED"),4),Geometry.Parse("M3,27 C9,4 24,2 36,26"));
        dc.DrawGeometry(null,Ink.Stroke(Ink.Brush("#8D96FF"),4),Geometry.Parse("M4,31 C13,13 24,10 36,29"));
        dc.DrawGeometry(null,Ink.Stroke(Ink.Brush("#D2BAFF"),4),Geometry.Parse("M11,31 C20,21 28,20 36,31"));
    }
}

// The outbound path and the return path have independent receipts.
public sealed class BridgeWire : FrameworkElement
{
    public static readonly DependencyProperty SentProperty=DependencyProperty.Register(nameof(Sent),typeof(bool),typeof(BridgeWire),new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ToneProperty=DependencyProperty.Register(nameof(Tone),typeof(string),typeof(BridgeWire),new FrameworkPropertyMetadata("",FrameworkPropertyMetadataOptions.AffectsRender));
    public bool Sent {get=>(bool)GetValue(SentProperty);set=>SetValue(SentProperty,value);}
    public string Tone {get=>(string)GetValue(ToneProperty);set=>SetValue(ToneProperty,value);}
    protected override void OnRender(DrawingContext dc)
    {
        double w=ActualWidth,y=ActualHeight/2;
        if (w<28)return;
        void Track(int direction,Brush color,bool solid)
        {
            var a=new Point(6,y+direction*3);
            var b=new Point(w-6,a.Y);
            var c=new Point(w/2,y+direction*13);
            var geometry=new StreamGeometry();
            using(var path=geometry.Open())
            {
                path.BeginFigure(a,false,false);
                path.BezierTo(new(w*.2,a.Y),new(w*.23,c.Y),c,true,false);
                path.BezierTo(new(w*.77,c.Y),new(w*.80,a.Y),b,true,false);
            }
            var stroke=Ink.Stroke(color,2);
            if(!solid)stroke.DashStyle=new DashStyle([2.4,3],0);
            dc.DrawGeometry(null,stroke,geometry);
            var pen=Ink.Stroke(color,1.8);
            var arrow=direction<0?b:a;
            dc.DrawLine(pen,new(arrow.X+direction*5,arrow.Y-4),arrow);
            dc.DrawLine(pen,new(arrow.X+direction*5,arrow.Y+4),arrow);
            var start=direction<0?a:b;
            dc.DrawEllipse(Brushes.White,pen,start,2.7,2.7);
            if(solid)
            {
                dc.PushOpacity(.14);
                dc.DrawEllipse(color,null,c,8.3,8.3);
                dc.Pop();
                dc.DrawEllipse(color,Ink.Stroke(Brushes.White,1.35),c,4.15,4.15);
            }
        }
        Track(-1,Ink.Brush(Sent?"#6463DC":"#A4AFCA"),Sent);
        Track(1,Ink.Brush(Tone switch {"green"=>"#109C84","red"=>"#DE7477",_=>"#A4AFCA"}),Tone=="green");
    }
}

public sealed class ProgressDial : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty=DependencyProperty.Register(nameof(Value),typeof(double),typeof(ProgressDial),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ToneProperty=DependencyProperty.Register(nameof(Tone),typeof(string),typeof(ProgressDial),new FrameworkPropertyMetadata("",FrameworkPropertyMetadataOptions.AffectsRender));
    public string Tone {get=>(string)GetValue(ToneProperty);set=>SetValue(ToneProperty,value);}
    public double Value {get=>(double)GetValue(ValueProperty);set=>SetValue(ValueProperty,value);}
    protected override void OnRender(DrawingContext dc)
    {
        double r=Math.Min(ActualWidth,ActualHeight)/2-3;
        if(r<1)return;
        var center=new Point(ActualWidth/2,ActualHeight/2);
        var stroke=Ink.Stroke(Ink.Brush(Tone switch {"green"=>"#0D9982","red"=>"#DB6967",_=>"#6465DB"}),4);
        dc.DrawEllipse(null,Ink.Stroke(Ink.Brush("#DFE5F0"),4),center,r,r);
        if (Value<=0)return;
        if (Value>=1) {dc.DrawEllipse(null,stroke,center,r,r);return;}
        double theta=Value*Math.Tau;
        var arc=new StreamGeometry();
        using(var part=arc.Open())
        {
            part.BeginFigure(new(center.X,center.Y-r),false,false);
            part.ArcTo(new(center.X+r*Math.Sin(theta),center.Y-r*Math.Cos(theta)),new(r,r),0,Value>.5,SweepDirection.Clockwise,true,false);
        }
        dc.DrawGeometry(null,stroke,arc);
    }
}
