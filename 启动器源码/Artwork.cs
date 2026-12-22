using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Shapes;
using System.Windows.Media.Imaging;
using System.IO;

static class Artwork
{
    static Color C(string hex) { return (Color)ColorConverter.ConvertFromString(hex); }
    public static SolidColorBrush Ink(string hex) { return new SolidColorBrush(C(hex)); }
    static void Add(Canvas sky, FrameworkElement element, double x, double y)
    {
        Canvas.SetLeft(element,x); Canvas.SetTop(element,y);
        sky.Children.Add(element);
    }
    static void Orbit(Canvas sky,double x,double y,double w,double h,int tilt,string color,double weight)
    {
        var e = new Ellipse {Width=w,Height=h,Stroke=Ink(color),StrokeThickness=weight,
            RenderTransformOrigin=new Point(.5,.5), RenderTransform=new RotateTransform(tilt)};
        Add(sky,e,x-w/2,y-h/2);
    }
    static void Star(Canvas sky,double x,double y,double size)
    {
        var star = new System.Windows.Shapes.Path {
            Data=Geometry.Parse("M 6,0 Q 6.5,5 12,6 Q 6.5,6.5 6,12 Q 5.5,6.5 0,6 Q 5.5,5.5 6,0 Z"),
            Fill=Ink("#F2FBFF"),Width=size,Height=size,Stretch=Stretch.Fill};
        Add(sky,star,x-size/2,y-size/2);
    }
    public static void Paint(Canvas sky,bool small)
    {
        var random = new Random(388);
        if(!small) {
            sky.Clip = new RectangleGeometry(new Rect(-20,0,350,176),18,18);
            var glow = new RadialGradientBrush(C("#845785FA"), C("#005177F5"));
            Add(sky,new Ellipse{Width=340,Height=335,Fill=glow},14,-70);
            for(int i=0;i<58;i++){
                double d = random.NextDouble()*1.7+.7;
                Add(sky,new Ellipse{Width=d,Height=d,Fill=Ink("#D9E9FF"),Opacity=random.NextDouble()*.65+.2},
                    5+random.NextDouble()*315,random.NextDouble()*185);
            }
            Orbit(sky,186,93,372,157,-23,"#3E92C7FF",1);
            Orbit(sky,186,93,309,124,-23,"#539BC3FF",1);
            Star(sky,60,68,12);Star(sky,283,103,10);Star(sky,246,21,7);
            Add(sky,new Ellipse{Width=9,Height=9,Fill=Ink("#97DAFF")},62,165);
        }
        Orbit(sky,186,93,232,66,-23,"#B2CFFF",small?10:2.2);
        var surface = new RadialGradientBrush{GradientOrigin=new Point(.27,.12), Center=new Point(.30,.18), RadiusX=.9, RadiusY=.9};
        surface.GradientStops.Add(new GradientStop(C("#D7F5FF"),0));
        surface.GradientStops.Add(new GradientStop(C("#7EBCFF"),.29));
        surface.GradientStops.Add(new GradientStop(C("#5A76F3"),.57));
        surface.GradientStops.Add(new GradientStop(C("#343BAB"),.78));
        surface.GradientStops.Add(new GradientStop(C("#192875"),1));
        var sphere=new Canvas{Width=125,Height=125,Clip=new EllipseGeometry(new Point(62.5,62.5),62.5,62.5)};
        Add(sphere,new Ellipse{Width=125,Height=125,Fill=surface},0,0);
        for(int i=0;i<9;i++) {
            Orbit(sphere,45+i*2,5+i*9,169+i*3,51,-23,i%3==0?"#1FE7F8FF":"#18E7F8FF",i==5?8:2.5);
        }
        Add(sky,sphere,123.5,30.5);
        var arc=new System.Windows.Shapes.Path{Data=Geometry.Parse("M 70,93 A 116,33 0 0 0 302,93"), Stroke=Ink("#E5F8FF"),
            StrokeThickness=small?11:3, RenderTransform=new RotateTransform(-23,186,93)};
        Add(sky,arc,0,0);
        if(!small){
            Add(sky,new Ellipse{Width=15,Height=15,Fill=new LinearGradientBrush(C("#FFE9AB"),C("#FA975E"),65)},94,139);
            Star(sky,132,38,15);
        }
    }
    public static RenderTargetBitmap Logo(int size)
    {
        var cv=new Canvas {Width=250,Height=250,Background=Ink("#213F90")};
        var sky=new Canvas{RenderTransform=new TranslateTransform(-61,32)};
        Paint(sky,true); cv.Children.Add(sky);
        cv.Clip=new RectangleGeometry(new Rect(0,0,250,250),56,56);
        cv.Measure(new Size(250,250)); cv.Arrange(new Rect(0,0,250,250)); cv.UpdateLayout();
        var img=new RenderTargetBitmap(size,size,96.0*size/250,96.0*size/250,PixelFormats.Pbgra32);
        img.Render(cv); img.Freeze();return img;
    }
}
