using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;

namespace EONStudio;

internal sealed class LumenWindow:Window
{
    readonly Canvas surface=new(){Height=230,Background=Brushes.AliceBlue,ClipToBounds=true};
    readonly Viewport3D preview=new(){Height=156,ClipToBounds=true};
    readonly ComboBox curve=new(){ItemsSource=new[]{"线性","二次曲线","三次样条"},SelectedIndex=2,Width=102};
    readonly TextBlock status=new(){VerticalAlignment=VerticalAlignment.Center};
    readonly Slider center=Range(.03,.97,.5),width=Range(.02,.94,.4),delta=Range(-.98,5,0);
    readonly double a,b,length;
    double scale;
    int handle=-1;
    static Slider Range(double min,double max,double value)=>new(){Minimum=min,Maximum=max,Value=value,Width=128,VerticalAlignment=VerticalAlignment.Center};
    public LumenWindow(Window owner,JsonObject vessel,bool editable){
        Owner=owner;Title="血管几何  ·  "+vessel["label"];Height=654;Width=890;MinWidth=800;MinHeight=632;
        FontFamily=owner.FontFamily;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Resources=new ResourceDictionary{Source=new Uri("NativeTheme.xaml",UriKind.Relative)};
        a=TreeModel.Value(vessel["R0"]??vessel["Rp"]);b=TreeModel.Value(vessel["R0"]??vessel["Rd"]);
        length=TreeModel.Value(vessel["L"]);
        if(a<=0||b<=0||length<=0)throw new InvalidDataException("长度和半径须为正值");
        var panel=new StackPanel{Margin=new Thickness(21),Background=Brushes.White};Content=panel;
        var top=new StackPanel{Orientation=Orientation.Horizontal};panel.Children.Add(top);
        var bottom=new DockPanel();
        void Button(Panel p,string title,Action act,bool primary=false){
            var btn=new Button{Content=title,Style=(Style)FindResource(primary?"Primary":"Outline")};
            btn.Click+=(_,_)=>{try{act();}catch(Exception ex){status.Text=ex.Message;}};
            DockPanel.SetDock(btn,Dock.Right);p.Children.Add(btn);
        }
        Button(top,"狭窄",()=>delta.Value=-.5);Button(top,"动脉瘤",()=>delta.Value=.7);
        Button(top,"原管径",()=>delta.Value=0);top.Children.Add(curve);
        var sliders=new WrapPanel{Margin=new Thickness(0,10,0,12)};panel.Children.Add(sliders);
        foreach(var (title,slider) in new[]{("中心位置",center),("病变长度",width),("直径变化",delta)}){
            sliders.Children.Add(new TextBlock{Text=title,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(7)});
            sliders.Children.Add(slider);slider.ValueChanged+=(_,_)=>Refresh();
        }
        panel.Children.Add(surface);panel.Children.Add(preview);
        panel.Children.Add(new TextBlock{Text=editable?"拖动中点调整位置和直径，拖动两侧调整长度。上图径向放大，下面为等比例开放管腔。":"外端血管可预览和导出。请在内部动脉应用病变，避免改变已有的外接端口。",Margin=new Thickness(0,6,0,12)});
        panel.Children.Add(bottom);
        if(editable)Button(bottom,"生成渐缩管段",()=>{if(delta.Value==0)throw new InvalidDataException("请先设置直径变化。");DialogResult=true;},true);
        Button(bottom,"导出 STL",()=>{
            var save=new Microsoft.Win32.SaveFileDialog{Filter="开放管腔，单位 mm|*.stl",FileName="lumen.stl"};
            if(save.ShowDialog(this)==true)Export(save.FileName);
        });
        bottom.Children.Add(status);
        curve.SelectionChanged+=(_,_)=>Refresh();surface.SizeChanged+=(_,_)=>Refresh();
        surface.MouseLeftButtonDown+=(_,e)=>{
            var p=e.GetPosition(surface);double x=(p.X-20)/(surface.ActualWidth-40);
            handle=Math.Abs(x-center.Value)<width.Value/4?1:0;surface.CaptureMouse();e.Handled=true;
        };
        surface.MouseMove+=(_,e)=>{
            if(handle<0||!surface.IsMouseCaptured)return;
            var p=e.GetPosition(surface);double x=(p.X-20)/(surface.ActualWidth-40);
            if(handle==1){
                center.Value=Math.Clamp(x,width.Value/2+.005,.995-width.Value/2);
                delta.Value=Math.Clamp((115-p.Y)/scale/(a+(b-a)*center.Value)-1,-.98,5);
            }else width.Value=Math.Clamp(2*Math.Abs(x-center.Value),.02,.94);
        };
        surface.MouseLeftButtonUp+=(_,_)=>{handle=-1;surface.ReleaseMouseCapture();};
    }
    internal void SetChange(double fraction)=>delta.Value=fraction;
    internal (double x,double r)[] Profile()=>Shape(a,b,center.Value,width.Value,delta.Value,curve.SelectedIndex);
    internal static (double x,double r)[] Shape(double a,double b,double center,double width,double change,int curve){
        int n=curve==0?1:4;
        var result=new List<(double,double)>{(0,a)};
        for(int i=-n;i<=n;i++){
            double t=Math.Abs((double)i/n),x=center+width*i/(2*n);
            double w=curve switch{0=>1-t,1=>1-t*t,_=>1-3*t*t+2*t*t*t};
            result.Add((x,(a+(b-a)*x)*(1+change*w)));
        }
        result.Add((1,b));return result.ToArray();
    }
    void Refresh(){
        if(surface.ActualWidth<60)return;
        width.Maximum=Math.Min(.94,2*Math.Min(center.Value,1-center.Value)-.01);
        var points=Profile();
        scale=100/Math.Max(Math.Max(a,b)*1.5,points.Max(p=>p.r));
        Point Map((double x,double r) p,int side=1)=>new(20+p.x*(surface.ActualWidth-40),115-side*p.r*scale);
        var tube=new Polygon{Stroke=Brushes.RoyalBlue,StrokeThickness=2,Fill=Brushes.LightBlue};
        foreach(var p in points)tube.Points.Add(Map(p));
        foreach(var p in points.Reverse())tube.Points.Add(Map(p,-1));
        surface.Children.Clear();surface.Children.Add(tube);
        foreach(var i in new[]{1,points.Length/2,points.Length-2}){
            var p=Map(points[i]);var dot=new Ellipse{Width=14,Height=14,Fill=Brushes.RoyalBlue,Stroke=Brushes.White,StrokeThickness=2};
            Canvas.SetLeft(dot,p.X-7);Canvas.SetTop(dot,p.Y-7);surface.Children.Add(dot);
        }
        status.Text=$"中心 {center.Value:P1}    长度 {length*width.Value*1000:G4} mm    直径 {delta.Value:+0.0%;-0.0%;0%}";
        double size=Math.Max(length*1.1,points.Max(p=>p.r)*15);
        preview.Camera=new OrthographicCamera(new Point3D(.75*length,size*.35,size),new Vector3D(-.25*length,-.35*size,-size),new Vector3D(0,1,0),size);
        var group=new Model3DGroup();
        group.Children.Add(new AmbientLight(Color.FromRgb(86,92,111)));
        group.Children.Add(new DirectionalLight(Colors.White,new Vector3D(-.2,-1,-.5)));
        var material=new DiffuseMaterial(Brushes.CornflowerBlue);
        group.Children.Add(new GeometryModel3D(Mesh(),material){BackMaterial=new DiffuseMaterial(Brushes.MidnightBlue)});
        preview.Children.Clear();preview.Children.Add(new ModelVisual3D{Content=group});
    }
    MeshGeometry3D Mesh(){
        var mesh=new MeshGeometry3D();const int sides=48;
        foreach(var (x,r) in Profile())for(int j=0;j<sides;j++){
            double theta=Math.Tau*j/sides;
            mesh.Positions.Add(new Point3D(length*x,r*Math.Cos(theta),r*Math.Sin(theta)));
        }
        for(int i=0;i<mesh.Positions.Count-sides;i++){
            int j=(i+1)%sides==0?i-sides+1:i+1;
            foreach(int index in new[]{i,j,i+sides,j,j+sides,i+sides})mesh.TriangleIndices.Add(index);
        }
        return mesh;
    }
    internal void Export(string path){
        var mesh=Mesh();
        using var file=new StreamWriter(path);
        file.WriteLine("solid lumen_mm");
        for(int i=0;i<mesh.TriangleIndices.Count;i+=3){
            Point3D P(int j)=>mesh.Positions[mesh.TriangleIndices[i+j]];
            var normal=Vector3D.CrossProduct(P(1)-P(0),P(2)-P(0));normal.Normalize();
            file.WriteLine(FormattableString.Invariant($"facet normal {normal.X} {normal.Y} {normal.Z}\nouter loop"));
            for(int j=0;j<3;j++){
                var p=P(j);file.WriteLine(FormattableString.Invariant($"vertex {p.X*1000} {p.Y*1000} {p.Z*1000}"));
            }
            file.WriteLine("endloop\nendfacet");
        }
        file.WriteLine("endsolid lumen_mm");
    }
}
